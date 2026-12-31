using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Layout;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Utils;
using AFMediaBar.Resources;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Collections.ObjectModel;
using System.Windows.Media;

namespace AFMediaBar.ViewModels.Pages;

/// <summary>设置页中可预览选择的显示模式。 / Display mode selectable for preview on the settings page.</summary>
public enum DisplayModeSelection
{
    Taskbar = 0,
    DynamicIsland = 1,
    DesktopCard = 2,
    FloatingBall = 3,
    FullPanel = 4
}

/// <summary>四种显示模式及任务栏轻度自定义。 / Four display modes and light taskbar customization.</summary>
public partial class DisplayModesViewModel : ObservableObject
{
    private readonly IDisplayMonitorService _displayMonitorService;
    private readonly TaskbarLengthConstraintsService _taskbarLengthConstraints;
    private readonly LocalizationService _localization;
    private bool _isRefreshing;
    private bool _isUpdatingExperience;
    private DisplayModeSelection _selectedMode = DisplayModeSelection.Taskbar;
    private IReadOnlyList<DisplayMonitorOption> _monitorOptions = Array.Empty<DisplayMonitorOption>();
    private IReadOnlyList<TaskbarMonitorSelectionItem> _taskbarMonitorOptions = Array.Empty<TaskbarMonitorSelectionItem>();
    private string _capsuleSolidColorHex = TaskbarExperienceSettings.DefaultCapsuleSolidColorHex;
    private bool _showCapsuleSolidColorError;

    /// <summary>精选纯色胶囊背景色板（8 组高质感配色）。 / Eight curated solid background swatches for the taskbar capsule.</summary>
    public static IReadOnlyList<string> CuratedCapsuleSolidColors { get; } =
    [
        "#181C24", // Obsidian
        "#232A38", // Slate
        "#121C2E", // Midnight
        "#162620", // Forest
        "#2B1820", // Wine
        "#F2F4F8", // Ivory
        "#0C0D10", // Pure Black
        "#2A241E"  // Warm Sand
    ];

    public IReadOnlyList<DisplayMonitorOption> MonitorOptions => _monitorOptions;
    /// <summary>可逐项勾选的任务栏目标列表；至少保留一项，既支持单选也支持多选。/ Individually selectable taskbar targets; at least one remains selected, supporting one or many.</summary>
    public IReadOnlyList<TaskbarMonitorSelectionItem> TaskbarMonitorOptions => _taskbarMonitorOptions;
    public IReadOnlyList<TaskbarMonitorSelectionItem> MonitorMap { get; private set; } = [];
    public bool HasMonitorMap => MonitorMap.Count > 0;
    public bool UsesPrimaryFallback => _taskbarMonitorOptions.Any(item => item.IsAvailable && item.IsPrimary) &&
        !_taskbarMonitorOptions.Any(item => item.IsAvailable && item.IsSelected);
    public string MonitorPickerHint => Translations.Get(HasMonitorMap
        ? "DisplayModes.Monitor.PickerHint" : "DisplayModes.Placement.Row.Monitor.Description");
    public WindowMode CurrentWindowMode => SettingsManager.Current.WindowMode;
    public CapsuleHost CapsulePlacement => SettingsManager.Current.CapsulePlacement;
    public string PlacementHint => Translations.Get("DisplayModes.Host." + CapsulePlacement);

    [RelayCommand]
    private void ChooseCapsuleHost(CapsuleHost host)
    {
        if (!Enum.IsDefined(host) || host == CapsulePlacement) return;
        EditCapsule(() => SettingsManager.Current.CapsulePlacement = host);
    }

    private void RaiseCapsulePlacement()
    {
        OnPropertyChanged(nameof(CapsulePlacement));
        OnPropertyChanged(nameof(PlacementHint));
        OnPropertyChanged(nameof(HostingModeText));
        OnPropertyChanged(nameof(CurrentWindowMode));
        OnPropertyChanged(nameof(IsTaskbarHostingActive));
        OnPropertyChanged(nameof(FloatingCapsuleHint));
    }
    public DisplayModeSelection SelectedMode => _selectedMode;
    public bool IsTaskbarMode => SelectedMode == DisplayModeSelection.Taskbar;
    public bool IsDynamicIslandMode => SelectedMode == DisplayModeSelection.DynamicIsland;
    public bool IsDesktopCardMode => SelectedMode == DisplayModeSelection.DesktopCard;
    public bool IsFloatingBallMode => SelectedMode == DisplayModeSelection.FloatingBall;
    public bool IsFullPanelMode => SelectedMode == DisplayModeSelection.FullPanel;
    public bool IsUnimplementedMode => IsDynamicIslandMode || IsFloatingBallMode;
    internal SurfaceEditHistory Edits { get; } = new();

    private void EditCapsule(Action action)
    {
        if (!_isRefreshing && IsTaskbarMode) Edits.Edit(SettingsResetScope.DisplayModes, action);
    }

    internal void EditDesktop(DesktopCardSettings settings)
    {
        if (!_isRefreshing && IsDesktopCardMode)
            Edits.Edit(SettingsResetScope.DesktopCard, () => SettingsManager.SetDesktopCardSettings(settings));
    }

    /// <summary>自动模式按当前目标的任务栏边缘预览。 / Preview the target taskbar's actual edge in automatic mode.</summary>
    public LayoutOrientationMode EffectiveOrientation => PreviewDirection.Orientation;
    /// <summary>竖向胶囊有空间显示歌名。 / The vertical host has space for text.</summary>
    public bool IsWideVertical => PreviewDirection.WideVertical;
    internal TaskbarPreviewDirection PreviewDirection { get; private set; } = new(LayoutOrientationMode.Horizontal, false, false, false);
    public bool CanHideCapsuleArtwork => EffectiveOrientation != LayoutOrientationMode.Vertical;
    public bool CanHideDesktopArtwork => DesktopLayout != DesktopCardStyle.SquareSleeve;
    public DesktopCardMaterial DesktopMaterial
    {
        get => SettingsManager.Current.DesktopCard.Material;
        set
        {
            if (value != DesktopMaterial && Enum.IsDefined(value))
                EditDesktop(SettingsManager.Current.DesktopCard with { Material = value });
        }
    }
    public bool DesktopFollowsPanel => DesktopMaterial == DesktopCardMaterial.FollowPanel;
    public bool DesktopFollowPanelMotion
    {
        get => SettingsManager.Current.DesktopCard.FollowPanelMotion;
        set
        {
            if (value != DesktopFollowPanelMotion && DesktopFollowsPanel)
                EditDesktop(SettingsManager.Current.DesktopCard with { FollowPanelMotion = value });
        }
    }
    public bool DesktopClear => DesktopMaterial == DesktopCardMaterial.Transparent;
    public bool DesktopSolid => DesktopMaterial == DesktopCardMaterial.SolidColor;
    public bool DesktopDarkText
    {
        get => SettingsManager.Current.DesktopCard.DarkTextOnClear;
        set
        {
            if (value != DesktopDarkText) EditDesktop(SettingsManager.Current.DesktopCard with { DarkTextOnClear = value });
        }
    }
    public string DesktopSolidHex => SettingsManager.Current.DesktopCard.SolidColor;
    public Brush DesktopSolidInk => SolidCardThemePalette.ResolvePrimaryInk(
        SolidCardThemePalette.ParseSolidColor(DesktopSolidHex)).R < 128 ? Brushes.Black : Brushes.White;

    [RelayCommand]
    private void SetDesktopSolidColor(string? hex)
    {
        if (DesktopSolid && ColorHex.TryParse(hex, out var color) && ColorHex.Format(color) != DesktopSolidHex)
            EditDesktop(SettingsManager.Current.DesktopCard with { SolidColor = ColorHex.Format(color) });
    }

    private void RefreshDesktopMaterial()
    {
        OnPropertyChanged(nameof(DesktopMaterial));
        OnPropertyChanged(nameof(DesktopClear));
        OnPropertyChanged(nameof(DesktopFollowsPanel));
        OnPropertyChanged(nameof(DesktopFollowPanelMotion));
        OnPropertyChanged(nameof(DesktopSolid));
        OnPropertyChanged(nameof(DesktopDarkText));
        OnPropertyChanged(nameof(DesktopSolidHex));
        OnPropertyChanged(nameof(DesktopSolidInk));
    }
    public DesktopCardStyle DesktopLayout
    {
        get => SettingsManager.Current.DesktopCard.Style;
        set
        {
            if (!_isRefreshing && IsDesktopCardMode && value != DesktopLayout)
                EditDesktop(SettingsManager.Current.DesktopCard with { Style = value });
        }
    }

    public PanelLayoutChoice CardLayout
    {
        get => PanelLayoutSelection.Read(SettingsManager.Current);
        set { if (!_isRefreshing && IsFullPanelMode) Edits.Edit(SettingsResetScope.FullPanel, () => PanelLayoutSelection.Select(value)); }
    }

    private static FullPanelPresentationSettings Panel => SettingsManager.Current.FullPanelPresentation;
    private void SetPanel(FullPanelPresentationSettings preferences)
    {
        if (!_isRefreshing && IsFullPanelMode && preferences != Panel)
            Edits.Edit(SettingsResetScope.FullPanel, () => SettingsManager.SetFullPanelPresentationSettings(preferences));
    }

    public PlayerVisualTheme CardTheme { get => Panel.VisualTheme; set => SetPanel(Panel with { VisualTheme = value }); }
    public bool CardCompact { get => Panel.Compact; set => SetPanel(Panel with { Compact = value }); }
    public bool CardStayOpen { get => Panel.StayOpen; set => SetPanel(Panel with { StayOpen = value }); }
    public bool CardHideArtwork { get => Panel.HideArtwork; set => SetPanel(Panel with { HideArtwork = value }); }

    /// <summary>
    /// 当前显示模式的文本，供页头状态芯片显示。它读的是真实 <see cref="WindowMode"/>，
    /// 而不是本页的预览选择——页内选择只改变高亮，从不切换窗口，两者不能混为一谈。
    /// 模式名取自与模式卡片相同的键，因此芯片与卡片任何时候都写作同一个词。
    /// Text for the header status chip. It reads the real <see cref="WindowMode"/> rather than this page's
    /// preview selection, because the in-page selection only changes the highlight and never switches the
    /// window; the two must not be conflated. The mode name comes from the same keys the mode cards use, so the
    /// chip and the cards always read as one word.
    /// </summary>
    public string HostingModeText => Translations.Format(
        "DisplayModes.Status.Current",
        Translations.Get(CapsulePlacement == CapsuleHost.Ball ? "DisplayModes.Mode.FloatingBall" :
            CurrentWindowMode == WindowMode.Taskbar ? "DisplayModes.Mode.Taskbar" : "Common.DynamicIsland"));

    /// <summary>
    /// 任务栏是否就是当前运行模式。模式卡片用它决定“当前模式”芯片是否显示，
    /// 取代以前写死在任务栏卡片上的那个芯片。
    /// Whether the taskbar really is the running mode. The mode cards use it to decide whether the
    /// "current mode" chip shows, replacing the chip that used to be hardcoded on the taskbar card.
    /// </summary>
    public bool IsTaskbarHostingActive => CurrentWindowMode == WindowMode.Taskbar;

    /// <summary>灵动岛背景方案。/ Dynamic-island background scheme.</summary>
    public DynamicIslandBackgroundMode DynamicIslandBackgroundMode
    {
        get => SettingsManager.Current.DynamicIslandBackgroundMode;
        set
        {
            if (_isRefreshing || SettingsManager.Current.DynamicIslandBackgroundMode == value) return;
            SettingsManager.Current.DynamicIslandBackgroundMode = value;
            SettingsManager.RaiseLayoutSettingsChanged(CurrentWindowMode, Orientation);
            OnPropertyChanged();
        }
    }

    /// <summary>灵动岛贴靠边缘。/ Edge where the dynamic island docks.</summary>
    public DynamicIslandEdge DynamicIslandEdge
    {
        get => SettingsManager.Current.DynamicIslandEdge;
        set
        {
            if (_isRefreshing || SettingsManager.Current.DynamicIslandEdge == value) return;
            SettingsManager.Current.DynamicIslandEdge = value;
            SettingsManager.Current.DynamicIslandEdgeDocked = true;
            SettingsManager.RaiseLayoutSettingsChanged(CurrentWindowMode, Orientation);
            OnPropertyChanged();
        }
    }

    public bool TrackChangeNotificationEnabled
    {
        get => NotificationSettings.Enabled;
        set => UpdateNotification(NotificationSettings with { Enabled = value });
    }

    public bool ShowTrackChangeNotificationWhenFullscreen
    {
        get => NotificationSettings.ShowWhenFullscreen;
        set => UpdateNotification(NotificationSettings with { ShowWhenFullscreen = value });
    }

    public int TrackChangeNotificationDurationSeconds
    {
        get => NotificationSettings.DurationMilliseconds / 1000;
        set => UpdateNotification(NotificationSettings with { DurationMilliseconds = value * 1000 });
    }

    public TrackChangeNotificationPosition TrackChangeNotificationPosition
    {
        get => NotificationSettings.Position;
        set => UpdateNotification(NotificationSettings with { Position = value });
    }

    public NotificationTargetMode TrackChangeNotificationTargetMode
    {
        get => NotificationSettings.TargetMode;
        set => UpdateNotification(NotificationSettings with { TargetMode = value });
    }

    public string? TrackChangeNotificationFixedMonitorDeviceId
    {
        get => NotificationSettings.FixedMonitorDeviceId ?? _displayMonitorService.ResolveFixedMonitor(null)?.DeviceId;
        set => UpdateNotification(NotificationSettings with { FixedMonitorDeviceId = value });
    }

    public bool CanSelectTrackChangeNotificationMonitor =>
        TrackChangeNotificationEnabled && TrackChangeNotificationTargetMode == NotificationTargetMode.Fixed;

    public bool HoverLayerEnabled
    {
        get => SettingsManager.Current.TaskbarExperience.HoverLayerEnabled;
        set => UpdateExperience(SettingsManager.Current.TaskbarExperience with { HoverLayerEnabled = value });
    }

    public bool FullLayerEnabled
    {
        get => SettingsManager.Current.TaskbarExperience.FullLayerEnabled;
        set => UpdateExperience(SettingsManager.Current.TaskbarExperience with { FullLayerEnabled = value });
    }

    public TaskbarInformationDensity Density
    {
        get => SettingsManager.Current.TaskbarExperience.Density;
        set => UpdateExperience(SettingsManager.Current.TaskbarExperience with { Density = value });
    }

    /// <summary>任务栏标题和歌手文字的对齐方式。 / Alignment of taskbar title and artist text.</summary>
    public TaskbarMediaTextAlignment MediaTextAlignment
    {
        get => SettingsManager.Current.TaskbarExperience.MediaTextAlignment;
        set => UpdateExperience(SettingsManager.Current.TaskbarExperience with { MediaTextAlignment = value });
    }

    // WPF's enum orders Center and Right differently. Bind by name, never by integer value.
    public string PreviewTextAlignment => MediaTextAlignment.ToString();
    public double PreviewTitleSize => Math.Min(31, 19 * SettingsManager.Current.TaskbarExperience.MediaFontSizePercent / 100d);

    /// <summary>
    /// 静置层与悬停层是否提供进入完整层的入口（文字区顶部细杠与悬停层按钮）。界面开关在本页静置层分区，
    /// 关闭后两个入口一起消失；完整层本身与托盘、菜单入口不受影响。
    /// Whether the rest and hover layers offer an entry into the full layer (the thin bar above the text and the hover layer's
    /// button). The switch sits in this page's rest section; turning it off removes both entries, while the full layer itself and
    /// the tray and menu entries stay as they are.
    /// </summary>
    public bool FullPanelEntryVisible
    {
        get => SettingsManager.Current.TaskbarExperience.FullPanelEntryVisible;
        set => UpdateExperience(SettingsManager.Current.TaskbarExperience with { FullPanelEntryVisible = value });
    }

    /// <summary>静置层是否显示底部的播放进度条。 / Whether the rest layer shows its bottom playback-progress bar.</summary>
    public bool RhythmModeEnabled
    {
        get => SettingsManager.Current.TaskbarExperience.RhythmModeEnabled;
        set => UpdateExperience(SettingsManager.Current.TaskbarExperience with { RhythmModeEnabled = value });
    }

    /// <summary>任务栏胶囊材质填充模式（全透明兼容 TranslucentTB / 哑光磨砂 / 封面取色 / 自定义纯色）。 / Material fill mode for the taskbar capsule (clear transparent, matte frosted, album-color adaptive, or custom solid color).</summary>
    public CapsuleBackgroundMode CapsuleBackgroundMode
    {
        get => SettingsManager.Current.TaskbarExperience.CapsuleBackgroundMode;
        set => UpdateExperience(SettingsManager.Current.TaskbarExperience with { CapsuleBackgroundMode = value, UseSystemCapsuleStyle = false });
    }

    /// <summary>仅让停靠胶囊跟随 Windows 外观。 / Follow the Windows style on the docked capsule only.</summary>
    public bool UseSystemCapsuleStyle
    {
        get => SettingsManager.Current.TaskbarExperience.UseSystemCapsuleStyle;
        set => UpdateExperience(SettingsManager.Current.TaskbarExperience with { UseSystemCapsuleStyle = value });
    }

    /// <summary>跟随系统时不选中手动材质，点选任何材质即可退出跟随。 / No manual swatch is selected while following Windows. Choosing one returns to manual mode.</summary>
    public CapsuleBackgroundMode? SelectedCapsuleMaterial
    {
        get => UseSystemCapsuleStyle ? null : CapsuleBackgroundMode;
        set { if (value is { } selected) CapsuleBackgroundMode = selected; }
    }

    /// <summary>当前是否选中哑光磨砂背景模式。 / Whether the matte frosted capsule background mode is selected.</summary>
    public bool IsFrostedCapsuleBackground => SelectedCapsuleMaterial == CapsuleBackgroundMode.FrostedGlass;

    /// <summary>哑光磨砂胶囊背景的浓度百分比（15–90%）。 / Frost density percentage (15–90%) for the matte frosted capsule background.</summary>
    public int CapsuleFrostedIntensityPercent
    {
        get => SettingsManager.Current.TaskbarExperience.Normalize().CapsuleFrostedIntensityPercent;
        set
        {
            var clamped = Math.Clamp(
                value,
                TaskbarExperienceSettings.MinimumCapsuleFrostedIntensityPercent,
                TaskbarExperienceSettings.MaximumCapsuleFrostedIntensityPercent);
            UpdateExperience(SettingsManager.Current.TaskbarExperience with { CapsuleFrostedIntensityPercent = clamped });
        }
    }

    /// <summary>哑光磨砂背景浓度文本表示。 / Display text for the matte frosted density percentage.</summary>
    public string CapsuleFrostedIntensityText => $"{CapsuleFrostedIntensityPercent}%";

    /// <summary>当前是否选中封面取色背景模式。 / Whether the album-color capsule background mode is selected.</summary>
    public bool IsAlbumCapsuleBackground => SelectedCapsuleMaterial == CapsuleBackgroundMode.AlbumColor;

    /// <summary>封面取色胶囊背景的不透明度百分比（25–100%）。 / Opacity percentage (25–100%) for the album-color capsule background.</summary>
    public int CapsuleAlbumOpacityPercent
    {
        get => SettingsManager.Current.TaskbarExperience.Normalize().CapsuleAlbumOpacityPercent;
        set
        {
            var clamped = Math.Clamp(
                value,
                TaskbarExperienceSettings.MinimumCapsuleAlbumOpacityPercent,
                TaskbarExperienceSettings.MaximumCapsuleAlbumOpacityPercent);
            UpdateExperience(SettingsManager.Current.TaskbarExperience with { CapsuleAlbumOpacityPercent = clamped });
        }
    }

    /// <summary>封面取色背景不透明度文本表示。 / Display text for the album-color opacity percentage.</summary>
    public string CapsuleAlbumOpacityText => $"{CapsuleAlbumOpacityPercent}%";

    /// <summary>当前是否选中自定义纯色背景模式。 / Whether the custom solid-color capsule background mode is selected.</summary>
    public bool IsSolidCapsuleBackground => SelectedCapsuleMaterial == CapsuleBackgroundMode.SolidColor;

    /// <summary>自定义纯色背景的十六进制颜色输入（#RRGGBB）；仅在合法时写回设置。 / Custom solid capsule hex input (#RRGGBB); persisted only when valid.</summary>
    public string CapsuleSolidColorHex
    {
        get => _capsuleSolidColorHex;
        set
        {
            if (!SetProperty(ref _capsuleSolidColorHex, value ?? string.Empty))
                return;

            if (!ColorHex.TryParse(_capsuleSolidColorHex, out var parsed))
                return;

            ShowCapsuleSolidColorError = false;
            OnPropertyChanged(nameof(CapsuleSolidPreviewBrush));
            if (!_isRefreshing)
                UpdateExperience(SettingsManager.Current.TaskbarExperience with { CapsuleSolidColor = ColorHex.Format(parsed) });
        }
    }

    /// <summary>十六进制颜色输入是否无效。 / Whether the custom solid hex input failed validation.</summary>
    public bool ShowCapsuleSolidColorError
    {
        get => _showCapsuleSolidColorError;
        private set => SetProperty(ref _showCapsuleSolidColorError, value);
    }

    /// <summary>用于 Hex 输入框旁色点预览的实时画刷。 / Live brush for the color preview dot beside the custom hex input.</summary>
    public string EffectiveSolidHex => ColorHex.TryParse(_capsuleSolidColorHex, out var color)
        ? ColorHex.Format(color) : SettingsManager.Current.TaskbarExperience.Normalize().CapsuleSolidColor;

    internal void DiscardSolidDraft()
    {
        SyncSolidCapsuleColorFromSettings();
        ShowCapsuleSolidColorError = false;
        OnPropertyChanged(nameof(CapsuleSolidColorHex));
        OnPropertyChanged(nameof(CapsuleSolidPreviewBrush));
    }

    public Brush CapsuleSolidPreviewBrush
    {
        get
        {
            if (!ColorHex.TryParse(_capsuleSolidColorHex, out var color) &&
                !ColorHex.TryParse(SettingsManager.Current.TaskbarExperience.Normalize().CapsuleSolidColor, out color))
            {
                ColorHex.TryParse(TaskbarExperienceSettings.DefaultCapsuleSolidColorHex, out color);
            }

            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }
    }

    /// <summary>校验当前输入的十六进制色值并在合法时规范化为 #RRGGBB。 / Validates the current hex input and normalizes valid colors to #RRGGBB.</summary>
    public void ValidateCapsuleSolidColor()
    {
        if (ColorHex.TryParse(_capsuleSolidColorHex, out var parsed))
        {
            ShowCapsuleSolidColorError = false;
            var formatted = ColorHex.Format(parsed);
            if (!string.Equals(_capsuleSolidColorHex, formatted, StringComparison.Ordinal))
            {
                _capsuleSolidColorHex = formatted;
                OnPropertyChanged(nameof(CapsuleSolidColorHex));
            }
            OnPropertyChanged(nameof(CapsuleSolidPreviewBrush));
            return;
        }

        ShowCapsuleSolidColorError = true;
    }

    /// <summary>自定义纯色背景的不透明度百分比（20–100%）。 / Opacity percentage (20–100%) for the custom solid capsule background.</summary>
    public int CapsuleSolidOpacityPercent
    {
        get => SettingsManager.Current.TaskbarExperience.Normalize().CapsuleSolidOpacityPercent;
        set
        {
            var clamped = Math.Clamp(
                value,
                TaskbarExperienceSettings.MinimumCapsuleSolidOpacityPercent,
                TaskbarExperienceSettings.MaximumCapsuleSolidOpacityPercent);
            UpdateExperience(SettingsManager.Current.TaskbarExperience with { CapsuleSolidOpacityPercent = clamped });
        }
    }

    /// <summary>自定义纯色背景不透明度文本表示。 / Display text for the custom solid opacity percentage.</summary>
    public string CapsuleSolidOpacityText => $"{CapsuleSolidOpacityPercent}%";

    /// <summary>是否开启任务栏胶囊边缘微光（含顶/底高光弧与声光边缘扫光）。 / Whether the taskbar capsule rim light is enabled.</summary>
    public bool CapsuleRimLightEnabled
    {
        get => SettingsManager.Current.TaskbarExperience.CapsuleRimLightEnabled;
        set => UpdateExperience(SettingsManager.Current.TaskbarExperience with { CapsuleRimLightEnabled = value });
    }

    /// <summary>在省电档单独启用边缘反光。 / Enable capsule reflection separately in efficiency mode.</summary>
    public bool CapsuleRimLightInEfficiency
    {
        get => SettingsManager.Current.TaskbarExperience.CapsuleRimLightInEfficiency;
        set => UpdateExperience(SettingsManager.Current.TaskbarExperience with { CapsuleRimLightInEfficiency = value });
    }

    /// <summary>是否允许在任务栏胶囊底部进度条上直接拖拽跳转进度。 / Whether direct dragging/clicking on the bottom progress rail seeks playback.</summary>
    public bool CapsuleProgressSeekEnabled
    {
        get => SettingsManager.Current.TaskbarExperience.CapsuleProgressSeekEnabled;
        set => UpdateExperience(SettingsManager.Current.TaskbarExperience with { CapsuleProgressSeekEnabled = value });
    }

    public bool TaskbarCornerEnabled
    {
        get => SettingsManager.Current.TaskbarExperience.TaskbarCornerEnabled;
        set => UpdateExperience(SettingsManager.Current.TaskbarExperience with { TaskbarCornerEnabled = value });
    }

    public bool TaskbarCornerActive => TaskbarCornerEnabled && PreviewDirection.Corner;
    public bool CanShowCornerMaterial => CornerHidesBackground &&
        (UseSystemCapsuleStyle || CapsuleBackgroundMode != CapsuleBackgroundMode.Transparent);

    public void ShowSelectedCapsuleMaterial()
    {
        if (CanShowCornerMaterial) ShowCornerBackground = true;
    }

    public bool FloatingCapsuleEnabled
    {
        get => SettingsManager.Current.TaskbarExperience.FloatingCapsuleEnabled;
        set => UpdateExperience(SettingsManager.Current.TaskbarExperience with { FloatingCapsuleEnabled = value });
    }

    private bool _hasHiddenTaskbar;
    public string FloatingCapsuleHint => Translations.Get(!IsTaskbarHostingActive ? "FloatingCapsule.SwitchHost" :
        !FloatingCapsuleEnabled && (!IsCapsuleEnabled || _hasHiddenTaskbar) ? "FloatingCapsule.HiddenHint" :
        "FloatingCapsule.DesktopHint");

    public bool FullscreenCapsuleClickable
    {
        get => SettingsManager.Current.TaskbarExperience.OverlayClickable;
        set
        {
            var current = SettingsManager.Current.TaskbarExperience;
            if (current.TrackNoticeOnly) return;
            UpdateExperience(current.GameModeEnabled
                ? current with { GameCapsule = current.GameCapsule with { Clickable = value } }
                : current with { FullscreenCapsuleClickable = value });
        }
    }

    public int FullscreenTimingIndex
    {
        get => (int)SettingsManager.Current.TaskbarExperience.DisplayTiming;
        set
        {
            var current = SettingsManager.Current.TaskbarExperience;
            var updated = current.WithDisplayTiming((OverlayTiming)value);
            if (updated != current) UpdateExperience(updated);
        }
    }

    public string FullscreenTimingHint => Translations.Get(SettingsManager.Current.TaskbarExperience.DisplayTiming switch
    {
        OverlayTiming.IncludePaused => "DisplayModes.GameCapsule.Timing.PausedHint",
        OverlayTiming.TrackNotice => "DisplayModes.GameCapsule.Timing.NoticeHint",
        _ => "DisplayModes.GameCapsule.Timing.PlayingHint"
    });

    public bool FullscreenCapsuleMotion
    {
        get => SettingsManager.Current.TaskbarExperience.OverlayMotion;
        set
        {
            var current = SettingsManager.Current.TaskbarExperience;
            if (current.TrackNoticeOnly) return;
            UpdateExperience(current.GameModeEnabled
                ? current with { GameCapsule = current.GameCapsule with { Motion = value } }
                : current with { FullscreenCapsuleMotion = value });
        }
    }

    public bool GameModeEnabled => SettingsManager.Current.TaskbarExperience.GameModeEnabled;

    public int FullscreenScopeIndex
    {
        get => (int)SettingsManager.Current.TaskbarExperience.FullscreenScope;
        set
        {
            var current = SettingsManager.Current.TaskbarExperience;
            var updated = current.WithFullscreenScope((OverlayScope)value);
            if (updated != current) UpdateExperience(updated);
        }
    }

    public string FullscreenScopeHint => Translations.Get(SettingsManager.Current.TaskbarExperience.FullscreenScope switch
    {
        OverlayScope.Games => "DisplayModes.GameCapsule.Scope.GameHint",
        OverlayScope.AllFullscreen => "DisplayModes.GameCapsule.Description",
        _ => "DisplayModes.GameCapsule.Scope.OffHint"
    });

    public int FullscreenStyleIndex
    {
        get => SettingsManager.Current.TaskbarExperience.OverlayCompact ? 0 : 1;
        set
        {
            var current = SettingsManager.Current.TaskbarExperience;
            if (current.TrackNoticeOnly || value is not (0 or 1) || value == FullscreenStyleIndex) return;
            UpdateExperience(current.WithOverlayCompact(value == 0));
        }
    }

    public string FullscreenClickHint => Translations.Get(FullscreenCapsuleClickable
        ? "DisplayModes.GameCapsule.Click.EnabledHint"
        : GameModeEnabled ? "DisplayModes.GameCapsule.Click.GameHint" : "DisplayModes.GameCapsule.Click.Description");

    public bool ShowPersistentControls => !SettingsManager.Current.TaskbarExperience.TrackNoticeOnly;
    public string FullscreenStyleHint => Translations.Get(SettingsManager.Current.TaskbarExperience.OverlayCompact
        ? "DisplayModes.GameCapsule.Style.LyricsHint" : "DisplayModes.GameCapsule.Style.FullHint");

    public bool ShowFullscreenOptions => SettingsManager.Current.TaskbarExperience.OverlayEnabled;

    public int FullscreenCapsulePositionIndex
    {
        get => GameCapsuleGesture.PositionChoice(SettingsManager.Current.TaskbarExperience.OverlayPosition);
        set
        {
            if (GameCapsuleGesture.TrySelectPosition(value, out var position))
                UpdateExperience(SettingsManager.Current.TaskbarExperience.WithOverlayPosition(position));
        }
    }

    /// <summary>主屏全屏时是否在副屏自动弹出桌面音乐卡片。 / Whether to automatically show the desktop music card on a secondary monitor when the primary monitor enters fullscreen.</summary>
    public bool DesktopCardAutoShowOnSecondaryFullscreen
    {
        get => SettingsManager.Current.DesktopCard.AutoShowOnSecondaryWhenPrimaryFullscreen;
        set
        {
            if (_isRefreshing)
                return;

            var current = SettingsManager.Current.DesktopCard;
            if (current.AutoShowOnSecondaryWhenPrimaryFullscreen == value)
                return;

            EditDesktop(current with { AutoShowOnSecondaryWhenPrimaryFullscreen = value });
            OnPropertyChanged();
        }
    }

    /// <summary>独立桌面音乐卡片是否隐藏专辑封面，仅保留歌词与播控。 / Whether to hide album artwork on the standalone desktop music card and keep lyrics and transport controls.</summary>
    public bool DesktopCardHideArtwork
    {
        get => SettingsManager.Current.DesktopCard.HideArtwork;
        set
        {
            if (_isRefreshing)
                return;

            var current = SettingsManager.Current.DesktopCard;
            if (current.HideArtwork == value)
                return;

            EditDesktop(current with { HideArtwork = value });
            OnPropertyChanged();
        }
    }

    private TaskbarMonitorSelectionItem? _secondaryMonitor;

    /// <summary>按实际全屏策略显示目标屏、分辨率与角落。 / Show the monitor, resolution and corner selected by the fullscreen policy.</summary>
    public string SecondaryTargetSummary
    {
        get
        {
            string corner = Translations.Get("DisplayModes.SecondaryCorner." + DesktopCardAutoShowSecondaryCorner);
            if (_secondaryMonitor is not { } target)
                return Translations.Format("DisplayModes.SecondaryCorner.Offline", corner);

            return Translations.Format("DisplayModes.SecondaryCorner.Target", target.Number, target.Resolution, corner);
        }
    }

    /// <summary>说明自动卡片的前置条件，预选角落不会打开开关。 / Explain auto-show conditions without enabling the feature.</summary>
    public string SecondaryCornerHint => Translations.Get(_secondaryMonitor is null
        ? "DisplayModes.SecondaryCorner.Waiting"
        : !DesktopCardAutoShowOnSecondaryFullscreen
            ? "DisplayModes.SecondaryCorner.Disabled"
            : SettingsManager.Current.DesktopCard.IsOpen
                ? "DisplayModes.SecondaryCorner.Manual"
                : "DisplayModes.Row.DesktopCardSecondaryCorner.Description");

    /// <summary>主屏全屏时在副屏工作区自动弹出桌面卡片的目标角落。 / Target corner of the secondary monitor work area where the desktop card auto-shows during primary fullscreen.</summary>
    public SecondaryMonitorCorner DesktopCardAutoShowSecondaryCorner
    {
        get => SettingsManager.Current.DesktopCard.Normalize().AutoShowSecondaryCorner;
        set
        {
            if (_isRefreshing)
                return;

            var normalized = Enum.IsDefined(value) ? value : SecondaryMonitorCorner.BottomRight;
            var current = SettingsManager.Current.DesktopCard;
            if (current.AutoShowSecondaryCorner == normalized)
                return;

            EditDesktop(current with { AutoShowSecondaryCorner = normalized });
            OnPropertyChanged();
        }
    }

    /// <summary>胶囊动效引擎模式（静谧原版 / 多频声光剧场）。 / Motion engine mode for the taskbar capsule.</summary>
    public CapsuleMotionMode CapsuleMotionMode
    {
        get => SettingsManager.Current.TaskbarExperience.CapsuleMotionMode;
        set => UpdateExperience(SettingsManager.Current.TaskbarExperience with { CapsuleMotionMode = value });
    }

    /// <summary>当前是否选中多频声光剧场模式且边缘微光已开启。 / Whether the Acoustic Kinetic Stage mode is active and rim light is enabled.</summary>
    public bool IsKineticStageMode => CapsuleRimLightEnabled && CapsuleMotionMode == CapsuleMotionMode.KineticStage;

    /// <summary>当前是否选中静谧模式且边缘微光已开启。 / Whether Quiet capsule mode is active and rim light is enabled.</summary>
    public bool IsQuietCapsuleMode => CapsuleRimLightEnabled && CapsuleMotionMode == CapsuleMotionMode.Quiet;

    /// <summary>多频声光剧场的动感强度百分比（30–150%）。 / Kinetic intensity percentage for the Acoustic Kinetic Stage (30–150%).</summary>
    public int CapsuleMotionIntensityPercent
    {
        get => SettingsManager.Current.TaskbarExperience.CapsuleMotionIntensityPercent;
        set => UpdateExperience(SettingsManager.Current.TaskbarExperience with { CapsuleMotionIntensityPercent = value });
    }

    /// <summary>动感强度百分比文本表示。 / Display text for the kinetic intensity percentage.</summary>
    public string CapsuleMotionIntensityText => $"{CapsuleMotionIntensityPercent}%";

    public bool RestProgressVisible
    {
        get => SettingsManager.Current.TaskbarExperience.RestProgressVisible;
        set => UpdateExperience(SettingsManager.Current.TaskbarExperience with { RestProgressVisible = value });
    }

    /// <summary>静置层是否显示频谱组件。 / Whether the rest layer shows the spectrum component.</summary>
    public bool SpectrumVisible
    {
        get => SettingsManager.Current.TaskbarExperience.SpectrumVisible;
        set => UpdateExperience(SettingsManager.Current.TaskbarExperience with { SpectrumVisible = value });
    }

    /// <summary>横向胶囊显示当前歌曲的红心。 / Show a favorite button for the current track in the horizontal capsule.</summary>
    public bool FavoriteVisible
    {
        get => SettingsManager.Current.TaskbarExperience.FavoriteVisible;
        set => UpdateExperience(SettingsManager.Current.TaskbarExperience with { FavoriteVisible = value });
    }

    /// <summary>静置层是否显示媒体控制按钮组。 / Whether the rest layer shows media controls buttons.</summary>
    public bool MediaControlsVisible
    {
        get => SettingsManager.Current.TaskbarExperience.MediaControlsVisible;
        set => UpdateExperience(SettingsManager.Current.TaskbarExperience with { MediaControlsVisible = value });
    }

    /// <summary>横向任务栏封面相对直径。/ Relative cover diameter on the horizontal taskbar.</summary>
    public int CapsuleArtworkScalePercent
    {
        get => SettingsManager.Current.TaskbarExperience.CapsuleArtworkScalePercent;
        set => UpdateExperience(SettingsManager.Current.TaskbarExperience with { CapsuleArtworkScalePercent = value });
    }

    /// <summary>播放时保持封面静止。/ Keep the cover still during playback.</summary>
    public bool CapsuleArtworkStatic
    {
        get => SettingsManager.Current.TaskbarExperience.CapsuleArtworkStatic;
        set => UpdateExperience(SettingsManager.Current.TaskbarExperience with { CapsuleArtworkStatic = value });
    }

    /// <summary>只对胶囊歌词使用斜体。/ Use italics for capsule lyrics only.</summary>
    public bool CapsuleLyricsItalic
    {
        get => SettingsManager.Current.TaskbarExperience.CapsuleLyricsItalic;
        set => UpdateExperience(SettingsManager.Current.TaskbarExperience with { CapsuleLyricsItalic = value });
    }

    /// <summary>横向任务栏胶囊已连接媒体时是否隐藏专辑封面，仅保留歌词/标题与其余组件。 / Whether to hide album artwork on horizontal taskbar capsules while connected.</summary>
    public bool HideCapsuleArtwork
    {
        get => SettingsManager.Current.TaskbarExperience.HideCapsuleArtwork;
        set => UpdateExperience(SettingsManager.Current.TaskbarExperience with { HideCapsuleArtwork = value });
    }

    /// <summary>静置层是否显示性能组件。 / Whether the rest layer shows the performance component.</summary>
    public bool PerformanceVisible
    {
        get => SettingsManager.Current.TaskbarExperience.PerformanceVisible;
        set => UpdateExperience(SettingsManager.Current.TaskbarExperience with { PerformanceVisible = value });
    }

    /// <summary>静置层是否显示输出设备按钮（点击打开设备菜单，滚轮切换设备）。 / Whether the rest layer shows the output-device button, which opens the device menu on click and switches devices on the wheel.</summary>
    public bool RestOutputDeviceVisible
    {
        get => SettingsManager.Current.TaskbarExperience.OutputDeviceVisible;
        set => UpdateExperience(SettingsManager.Current.TaskbarExperience with { OutputDeviceVisible = value });
    }

    /// <summary>静置层是否显示音量按钮（点击打开音量菜单，滚轮调节当前来源音量）。 / Whether the rest layer shows the volume button, which opens the volume menu on click and adjusts the current source on the wheel.</summary>
    public bool RestVolumeVisible
    {
        get => SettingsManager.Current.TaskbarExperience.VolumeVisible;
        set => UpdateExperience(SettingsManager.Current.TaskbarExperience with { VolumeVisible = value });
    }

    /// <summary>
    /// 横向胶囊的全部可排序组件，包括封面与文字。
    /// All reorderable components in the horizontal capsule, including artwork and text.
    /// </summary>
    public ObservableCollection<TaskbarRestComponentSettingItem> RestOrderEntries { get; } = [];

    /// <summary>
    /// "没有媒体时显示"列表：快速启动小音符（默认开）、频谱、性能监控、输出设备按钮、音量按钮。
    ///
    /// 封面与媒体文字不在这个列表里、也不提供开关：没有媒体时它们没有任何内容可显示，因此一定不显示；一个都不勾选时整条媒体栏隐藏。
    /// The "shown without media" list: the quick-launch note (on by default), the spectrum, the performance monitor, the output-device button, and the
    /// volume button.
    ///
    /// The artwork and the media text are absent from this list and carry no switch: with no media they have nothing to display and are therefore
    /// never shown; with nothing checked the whole bar is hidden.
    /// </summary>
    public ObservableCollection<TaskbarRestComponentSettingItem> IdleComponentEntries { get; } = [];

    /// <summary>
    /// 重建两张静置层列表（顺序按设置、显隐按"没有媒体时保留"的取值）。
    ///
    /// 顺序与显隐没有变化时只重取显示名（语言可能刚换过）：列表里没有任何变化时重建它，会让 ItemsControl 重新生成全部行，
    /// 拖动一个无关的滑杆也会把这两份列表闪一下。
    /// Rebuilds both rest-layer lists (the order from the settings, the switches from the "kept without media" value).
    ///
    /// When neither the order nor the switches changed, only the display names are re-read (the language may have just changed): rebuilding a list in
    /// which nothing changed makes the ItemsControl regenerate every row and flashes both lists even while an unrelated slider is dragged.
    /// </summary>
    private void RefreshRestComponentEntries()
    {
        var experience = SettingsManager.Current.TaskbarExperience.Normalize();
        var order = TaskbarRestLayoutPolicy.ResolveOrder(experience.RestComponentOrder)
            .Where(component => component != TaskbarRestComponent.Performance)
            .ToArray();
        var kept = TaskbarRestLayoutPolicy.ResolveIdleComponents(experience.IdleComponents);

        var orderUnchanged = RestOrderEntries.Count == order.Length &&
                             RestOrderEntries.Select(entry => entry.Component).SequenceEqual(order);
        var idleUnchanged = IdleComponentEntries.Count == IdleVisibilityOrder.Count &&
                            IdleComponentEntries.Select(entry => entry.Component).SequenceEqual(IdleVisibilityOrder) &&
                            IdleComponentEntries.All(entry => entry.IsVisible == kept.Contains(entry.Component));

        if (orderUnchanged && idleUnchanged)
        {
            foreach (var entry in RestOrderEntries)
            {
                entry.DisplayName = Translations.Get(TaskbarRestComponentSettingItem.ResolveNameKey(entry.Component));
                entry.Description = Translations.Get(TaskbarRestComponentSettingItem.ResolveDescriptionKey(entry.Component));
            }
            RefreshOrderVisibility();

            RefreshIdleLabels();
            return;
        }

        foreach (var entry in RestOrderEntries)
        {
            entry.VisibilityChanged -= OnRestComponentVisibilityChanged;
        }

        foreach (var entry in IdleComponentEntries)
        {
            entry.VisibilityChanged -= OnRestComponentVisibilityChanged;
        }

        RestOrderEntries.Clear();
        foreach (var component in order)
        {
            if (component == TaskbarRestComponent.Performance)
                continue;
            RestOrderEntries.Add(new TaskbarRestComponentSettingItem(
                component,
                canMove: true,
                isVisible: true));
        }

        IdleComponentEntries.Clear();
        foreach (var component in IdleVisibilityOrder)
        {
            var entry = new TaskbarRestComponentSettingItem(
                component,
                canMove: false,
                isVisible: kept.Contains(component),
                useQuickLaunchName: component == TaskbarRestComponent.Artwork);
            entry.VisibilityChanged += OnRestComponentVisibilityChanged;
            IdleComponentEntries.Add(entry);
        }

        RefreshIdleLabels();
        RefreshMoveActions();
        RefreshOrderVisibility();
        OnPropertyChanged(nameof(RestOrderEntries));
        OnPropertyChanged(nameof(IdleComponentEntries));
    }

    // 横向和纵向任务栏可以共存。预览方向只影响说明，另一块屏幕上的选择仍然可用。
    // A horizontal bar may still be active on a second monitor. Keep its choices editable.
    private void RefreshIdleLabels()
    {
        bool vertical = EffectiveOrientation == LayoutOrientationMode.Vertical;
        foreach (var entry in IdleComponentEntries)
        {
            entry.DisplayName = Translations.Get(entry.Component == TaskbarRestComponent.Artwork
                ? TaskbarRestComponentSettingItem.QuickLaunchNoteNameKey
                : TaskbarRestComponentSettingItem.ResolveNameKey(entry.Component));
            entry.Description = Translations.Get(entry.Component switch
            {
                TaskbarRestComponent.Artwork => TaskbarRestComponentSettingItem.QuickLaunchNoteDescriptionKey,
                TaskbarRestComponent.MediaControls => "Settings.Preview.IdleControlsHint",
                TaskbarRestComponent.Spectrum when vertical => "Settings.Preview.VerticalIdleSpectrum",
                TaskbarRestComponent.OutputDevice when vertical => "DisplayModes.Rest.Row.DeviceButton.Vertical",
                TaskbarRestComponent.Volume when vertical => "DisplayModes.Rest.Row.VolumeButton.Vertical",
                _ => TaskbarRestComponentSettingItem.ResolveDescriptionKey(entry.Component)
            });
        }
    }

    internal CapsulePreviewLayout CreateCapsulePreview(bool idle) =>
        PreviewDirection.NoRoom ? new([], false, true, idle, Trimmed: true) :
        CapsulePreviewLayout.Create(SettingsManager.Current, idle, TaskbarWidthPreviewDip, AvailableTaskbarLengthDip,
            EffectiveOrientation, IsWideVertical);

    private void RefreshOrderVisibility()
    {
        var settings = SettingsManager.Current;
        var playing = CreateCapsulePreview(idle: false);
        for (var index = 0; index < RestOrderEntries.Count; index++)
            RestOrderEntries[index].RefreshOrderStatus(settings.TaskbarExperience, playing, index + 1, RestOrderEntries.Count, settings.QQMusicFavorite.Enabled);
    }

    /// <summary>
    /// "没有媒体时显示"列表的条目集合与顺序：快速启动小音符在最前，其余按顺序列表里排出来的先后。
    /// The set and order of the "shown without media" list: the quick-launch note first, the rest in the order the order list arranged them.
    /// </summary>
    private static IReadOnlyList<TaskbarRestComponent> IdleVisibilityOrder { get; } =
    [
        TaskbarRestComponent.Artwork,
        TaskbarRestComponent.Spectrum,
        TaskbarRestComponent.MediaControls,
        TaskbarRestComponent.OutputDevice,
        TaskbarRestComponent.Volume
    ];

    private void OnRestComponentVisibilityChanged(TaskbarRestComponentSettingItem entry) => SaveIdleComponents();

    /// <summary>
    /// 把"没有媒体时显示"写回设置。勾选项恰好等于默认值（只有小音符）时写回"未配置"，
    /// 这样"没动过"与"手动勾回默认"在设置文件里长得一样；一个都不勾时写回空列表，表示整条媒体栏隐藏。
    /// Writes the "shown without media" switches back into the settings. A selection exactly equal to the default (the note alone) is stored as
    /// "never configured", so "never touched" and "switched back to the default" look the same in the settings file; nothing checked is stored as an
    /// empty list, which hides the whole bar.
    /// </summary>
    private void SaveIdleComponents()
    {
        var selected = IdleComponentEntries
            .Where(entry => entry.IsVisible)
            .Select(entry => entry.Component)
            .ToArray();
        var isDefault = selected.SequenceEqual(TaskbarRestLayoutPolicy.DefaultIdleComponents);
        UpdateExperience(SettingsManager.Current.TaskbarExperience with
        {
            IdleComponents = isDefault ? null : selected
        });
    }

    [RelayCommand]
    private void MoveRestComponentUp(TaskbarRestComponentSettingItem? entry) => MoveRestComponent(entry, -1);

    [RelayCommand]
    private void MoveRestComponentDown(TaskbarRestComponentSettingItem? entry) => MoveRestComponent(entry, 1);

    /// <summary>
    /// 移动一个完整的交互组件。 / Move a whole interactive component.
    /// </summary>
    private void MoveRestComponent(TaskbarRestComponentSettingItem? entry, int offset)
    {
        if (entry is null || !entry.CanMove)
        {
            return;
        }

        var index = RestOrderEntries.IndexOf(entry);
        var target = index + offset;
        if (index < 0 || target < 0 || target >= RestOrderEntries.Count)
        {
            return;
        }

        RestOrderEntries.Move(index, target);
        SaveRestComponentOrder();
    }

    /// <summary>把可排序段的顺序写回设置：恰好等于默认顺序时写回"未配置"，与歌词来源列表同一处理。/ Writes the reorderable order back into the settings: an order exactly equal to the default is stored as "never configured", the same handling as the lyric-source list.</summary>
    private void SaveRestComponentOrder()
    {
        RefreshMoveActions();
        var ordered = RestOrderEntries
            .Where(entry => entry.CanMove)
            .Select(entry => entry.Component)
            .ToArray();
        var isDefault = ordered.SequenceEqual(
            TaskbarRestLayoutPolicy.DefaultOrder.Where(component => component != TaskbarRestComponent.Performance));
        UpdateExperience(SettingsManager.Current.TaskbarExperience with
        {
            RestComponentOrder = isDefault ? null : ordered
        });
    }

    private void RefreshMoveActions()
    {
        for (int index = 0; index < RestOrderEntries.Count; index++)
        {
            var entry = RestOrderEntries[index];
            entry.CanMoveUp = entry.CanMove && index > 0;
            entry.CanMoveDown = entry.CanMove && index < RestOrderEntries.Count - 1;
        }
    }

    [RelayCommand]
    private void ResetRestComponentOrder()
    {
        var defaults = TaskbarRestLayoutPolicy.DefaultOrder.ToList();
        var ordered = RestOrderEntries.OrderBy(entry => defaults.IndexOf(entry.Component))
            .ToArray();
        for (var i = 0; i < ordered.Length; i++)
        {
            var current = RestOrderEntries.IndexOf(ordered[i]);
            if (current != i)
            {
                RestOrderEntries.Move(current, i);
            }
        }

        SaveRestComponentOrder();
    }

    public bool HoverPlayPauseVisible
    {
        get => HoverControls.PlayPauseVisible;
        set => UpdateHoverControls(HoverControls with { PlayPauseVisible = value });
    }

    public bool HoverPreviousNextVisible
    {
        get => HoverControls.PreviousNextVisible;
        set => UpdateHoverControls(HoverControls with { PreviousNextVisible = value });
    }

    public bool HoverOutputDeviceVisible
    {
        get => HoverControls.OutputDeviceVisible;
        set => UpdateHoverControls(HoverControls with { OutputDeviceVisible = value });
    }

    public bool HoverAudioControlVisible
    {
        get => HoverControls.AudioControlVisible;
        set => UpdateHoverControls(HoverControls with { AudioControlVisible = value });
    }

    public bool HoverProgressVisible
    {
        get => HoverControls.ProgressVisible;
        set => UpdateHoverControls(HoverControls with { ProgressVisible = value });
    }

    private TaskbarHoverControlsSettings HoverControls =>
        SettingsManager.Current.TaskbarExperience.HoverControls;

    /// <summary>当前模式的组件间距（DIP）。/ Component gap for the current mode in DIP.</summary>
    public double ComponentSpacingDip
    {
        get => SettingsManager.Current.TaskbarExperience.ComponentSpacingDip;
        set => UpdateExperience(SettingsManager.Current.TaskbarExperience with { ComponentSpacingDip = value });
    }

    public TaskbarLengthMode TaskbarWidthMode
    {
        get => SettingsManager.Current.TaskbarExperience.LengthMode;
        // Changing mode must not replace the saved width with a temporary monitor constraint.
        set => UpdateExperience(SettingsManager.Current.TaskbarExperience with { LengthMode = value });
    }

    public bool UsesFixedTaskbarLength => TaskbarWidthMode == TaskbarLengthMode.Fixed;
    public double FixedTaskbarLengthMinimum => Math.Clamp(Math.Ceiling(_taskbarLengthConstraints.MinimumLengthDip),
        TaskbarExperienceSettings.MinimumStoredFixedLengthDip, TaskbarExperienceSettings.MaximumStoredFixedLengthDip);
    public double FixedTaskbarLengthMaximum => Math.Max(FixedTaskbarLengthMinimum,
        Math.Min(TaskbarExperienceSettings.MaximumStoredFixedLengthDip, Math.Floor(_taskbarLengthConstraints.MaximumLengthDip)));
    public bool CanAdjustFixedTaskbarLength => FixedTaskbarLengthMaximum > FixedTaskbarLengthMinimum;
    private bool _previewHasTimeline = true;

    internal void SetPreviewTimeline(bool available)
    {
        if (_previewHasTimeline == available) return;
        _previewHasTimeline = available;
        RaiseWidthPreviewProperties();
        RefreshOrderVisibility();
    }

    internal double AvailableTaskbarLengthDip => _taskbarLengthConstraints.AvailableLengthDip;

    /// <summary>按可用空间限制的实际长度，自动宽度由内容决定。/ Effective length in DIP, or automatic sizing for content width.</summary>
    public double TaskbarWidthPreviewDip
    {
        get
        {
            if (!UsesFixedTaskbarLength) return double.NaN;
            var settings = SettingsManager.Current;
            double requested = Math.Max(_taskbarLengthConstraints.MinimumLengthDip, settings.TaskbarExperience.FixedLengthDip);
            if (requested >= AvailableTaskbarLengthDip) return AvailableTaskbarLengthDip;
            return Math.Min(AvailableTaskbarLengthDip, Math.Max(requested, CapsulePreviewLayout.MinimumPlayingWidth(settings, _previewHasTimeline)));
        }
    }

    public double FixedTaskbarLengthDip
    {
        get => Math.Clamp(
            SettingsManager.Current.TaskbarExperience.FixedLengthDip,
            FixedTaskbarLengthMinimum,
            FixedTaskbarLengthMaximum);
        set
        {
            if (!CanAdjustFixedTaskbarLength || !double.IsFinite(value)) return;
            var requested = Math.Clamp(value, FixedTaskbarLengthMinimum, FixedTaskbarLengthMaximum);
            if (requested != FixedTaskbarLengthDip)
                UpdateExperience(SettingsManager.Current.TaskbarExperience with { FixedLengthDip = requested });
        }
    }

    /// <summary>区分保存宽度与当前窄任务栏的显示宽度。/ Distinguishes the stored length from the current constrained width.</summary>
    public string FixedTaskbarLengthNotice
    {
        get
        {
            if (!UsesFixedTaskbarLength) return string.Empty;
            double saved = SettingsManager.Current.TaskbarExperience.FixedLengthDip;
            double effective = TaskbarWidthPreviewDip;
            if (!CanAdjustFixedTaskbarLength)
                return Translations.Format("DisplayModes.Width.NoRange", saved, effective);
            return Math.Round(saved) == Math.Round(effective)
                ? string.Empty : Translations.Format("DisplayModes.Width.Limited", saved, effective);
        }
    }

    /// <summary>固定宽度的可选范围和当前限制。/ Selectable width range and any active limit.</summary>
    public string FixedTaskbarLengthRangeText => CanAdjustFixedTaskbarLength
        ? (Translations.Format("DisplayModes.Width.RangeText", FixedTaskbarLengthMinimum, FixedTaskbarLengthMaximum)
            + " " + FixedTaskbarLengthNotice).TrimEnd()
        : FixedTaskbarLengthNotice;

    public bool FullPanelMediaInfoVisible
    {
        get => FullPanelSettings.MediaInfoVisible;
        set => UpdateFullPanelGroup(FullPanelGroup.MediaInfo, value);
    }

    public bool FullPanelMediaControlsVisible
    {
        get => FullPanelSettings.MediaControlsVisible;
        set => UpdateFullPanelGroup(FullPanelGroup.MediaControls, value);
    }

    public bool FullPanelAudioControlsVisible
    {
        get => FullPanelSettings.AudioControlsVisible;
        set => UpdateFullPanelGroup(FullPanelGroup.AudioControls, value);
    }

    public bool CanToggleFullPanelMediaInfo => CanToggleFullPanelGroup(FullPanelSettings.MediaInfoVisible);
    public bool CanToggleFullPanelMediaControls => CanToggleFullPanelGroup(FullPanelSettings.MediaControlsVisible);
    public bool CanToggleFullPanelAudioControls => CanToggleFullPanelGroup(FullPanelSettings.AudioControlsVisible);

    /// <summary>
    /// 完整层当前生效的分区组合，作为状态文本显示。三个名称与「套用预设」按钮上的文案取自同一批键。
    /// The section combination the full panel currently uses, shown as a status text. The three names come from the
    /// same keys as the captions on the "apply a preset" buttons.
    /// </summary>
    public string FullPanelLayoutStatus => FullPanelSettings == TaskbarFullPanelSettings.Compact
        ? Translations.Get("DisplayModes.Full.Preset.Compact")
        : FullPanelSettings == TaskbarFullPanelSettings.Full
            ? Translations.Get("DisplayModes.Full.Preset.Full")
            : Translations.Get("DisplayModes.Full.Preset.Custom");

    private TaskbarFullPanelSettings FullPanelSettings => SettingsManager.Current.TaskbarExperience.FullPanel.Normalize();

    /// <summary>
    /// 灵动岛模式自己的背景样式。它写在 <c>DynamicIslandSurface</c> 上，与任务栏表面互相独立。
    /// 界面位于显示模式页的灵动岛分区，因此属性也归这里，避免同一份设置被两个视图模型各写一次。
    /// The dynamic island's own background style, stored on <c>DynamicIslandSurface</c> and independent of the
    /// taskbar surface. The interface lives in the display-mode page's island section, so the property lives here
    /// too and one setting is never written from two view models.
    /// </summary>
    public PlayerSurfaceStyle IslandSurfaceStyle
    {
        get => IslandSurface.Style;
        set => PublishIslandSurface(IslandSurface with { Style = value });
    }

    /// <inheritdoc cref="IslandSurfaceStyle" />
    public int IslandSurfaceOpacityPercent
    {
        get => IslandSurface.BackgroundOpacityPercent;
        set => PublishIslandSurface(IslandSurface with { BackgroundOpacityPercent = value });
    }

    /// <inheritdoc cref="IslandSurfaceStyle" />
    public double IslandSurfaceCornerRadiusDip
    {
        get => IslandSurface.CornerRadiusDip;
        set => PublishIslandSurface(IslandSurface with { CornerRadiusDip = value });
    }

    private static ModeSurfaceSettings IslandSurface => SettingsManager.Current.DynamicIslandSurface;

    private void PublishIslandSurface(ModeSurfaceSettings settings)
    {
        SettingsManager.Current.DynamicIslandSurface = settings.Normalize();
        OnPropertyChanged(nameof(IslandSurfaceStyle));
        OnPropertyChanged(nameof(IslandSurfaceOpacityPercent));
        OnPropertyChanged(nameof(IslandSurfaceCornerRadiusDip));
    }

    public LayoutOrientationMode Orientation
    {
        get => SettingsManager.Current.LayoutOrientationMode;
        set
        {
            if (_isRefreshing || SettingsManager.Current.LayoutOrientationMode == value) return;
            EditCapsule(() => SettingsManager.Current.LayoutOrientationMode = value);
            SettingsManager.RaiseLayoutSettingsChanged(SettingsManager.Current.WindowMode, value);
            OnPropertyChanged();
        }
    }

    public TaskbarBarPosition TaskbarPosition
    {
        get => SettingsManager.Current.MonitorDocks.FirstOrDefault()?.Position ?? SettingsManager.Current.Position;
        set
        {
            if (_isRefreshing || !IsTaskbarMode ||
                !TaskbarCornerEnabled && SettingsManager.Current.MonitorDocks.Count == 0 && SettingsManager.Current.TaskbarDock == (value, 0, null))
                return;
            EditCapsule(() =>
            {
                if (TaskbarCornerEnabled)
                    SettingsManager.Current.TaskbarExperience = SettingsManager.Current.TaskbarExperience with { TaskbarCornerEnabled = false };
                SettingsManager.Current.TaskbarDock = (value, 0, null);
            });
        }
    }

    [RelayCommand]
    private void ChooseTaskbarPosition(TaskbarBarPosition position) => TaskbarPosition = position;

    public string TaskbarDockHint =>
        SettingsManager.Current.MonitorDocks.Count > 0 || SettingsManager.Current.TaskbarBarManualPadding != 0 || SettingsManager.Current.TaskbarBarSlotCenter is not null
        ? Translations.Format("DisplayModes.Placement.Manual", TaskbarPosition switch
        {
            TaskbarBarPosition.Start => DockStartLabel,
            TaskbarBarPosition.Center => Translations.Get("DisplayModes.Placement.Zone.Center"),
            TaskbarBarPosition.End => DockEndLabel,
            _ => Translations.Get("DisplayModes.Placement.Zone.Auto")
        })
        : Translations.Get(TaskbarPosition switch
        {
            TaskbarBarPosition.Start => "DisplayModes.Placement.Zone.Start.Hint",
            TaskbarBarPosition.Center => "DisplayModes.Placement.Zone.Center.Hint",
            TaskbarBarPosition.End => "DisplayModes.Placement.Zone.End.Hint",
            _ => "DisplayModes.Placement.Row.Position.Description"
        });

    public string DockStartLabel => Translations.Get(EffectiveOrientation == LayoutOrientationMode.Vertical
        ? "DisplayModes.Placement.Zone.Top" : "DisplayModes.Placement.Zone.Start");

    public string DockEndLabel => Translations.Get(EffectiveOrientation == LayoutOrientationMode.Vertical
        ? "DisplayModes.Placement.Zone.Bottom" : "DisplayModes.Placement.Zone.End");

    public bool IsCapsuleEnabled
    {
        get => SettingsManager.Current.TaskbarBarEnabled;
        set => EditCapsule(() => SettingsManager.Current.TaskbarBarEnabled = value);
    }

    public bool IsTaskbarPositionLocked
    {
        get => SettingsManager.Current.TaskbarBarPositionLocked;
        set => EditCapsule(() => SettingsManager.Current.TaskbarBarPositionLocked = value);
    }

    public bool IsTaskbarAvoidingIcons
    {
        get => SettingsManager.Current.TaskbarBarAvoidIcons;
        set
        {
            EditCapsule(() => SettingsManager.Current.TaskbarBarAvoidIcons = value);
            SettingsManager.RaiseLayoutSettingsChanged(CurrentWindowMode, Orientation);
        }
    }

    public double TaskbarCrossAxisOffsetDip
    {
        get => SettingsManager.Current.TaskbarBarCrossAxisOffsetDip;
        set
        {
            EditCapsule(() => SettingsManager.Current.TaskbarBarCrossAxisOffsetDip = value);
            SettingsManager.RaiseLayoutSettingsChanged(CurrentWindowMode, Orientation);
        }
    }

    /// <summary>
    /// 创建显示模式页的视图模型并订阅设置、显示器与长度约束三处变化。
    /// 三个订阅源都是单例，因此订阅与进程同寿命，不需要退订。
    /// Creates the display-mode view model and subscribes to settings, monitor, and length-constraint changes.
    /// All three sources are singletons, so the subscriptions live as long as the process and never need cancelling.
    /// </summary>
    /// <param name="displayMonitorService">显示器目录，供目标显示器下拉框使用。/ Display catalog behind the target-monitor drop-down.</param>
    /// <param name="taskbarLengthConstraints">任务栏可用长度约束，决定固定宽度的取值范围。/ Taskbar length constraints that bound the fixed width.</param>
    /// <param name="localization">
    /// 界面语言。本页有三处文案由代码拼出（页头状态芯片、固定宽度可用范围、显示器名称），语言变化时必须重新取值。
    /// 它是必填依赖：可省略的依赖会留下一条"忘记注入就静默不刷新"的路径，而这里没有合理的缺省语言。
    /// Interface language. Three strings on this page are composed in code (the header status chip, the fixed-width
    /// available range, and the monitor names) and have to be re-read when the language changes. It is a required dependency:
    /// an omittable one leaves a path where forgetting to inject it silently skips the refresh, and there is no sensible
    /// default language here.
    /// </param>
    public DisplayModesViewModel(
        IDisplayMonitorService displayMonitorService,
        TaskbarLengthConstraintsService taskbarLengthConstraints,
        LocalizationService localization)
    {
        _displayMonitorService = displayMonitorService;
        _taskbarLengthConstraints = taskbarLengthConstraints;
        _localization = localization;
        _capsuleSolidColorHex = SettingsManager.Current.TaskbarExperience.Normalize().CapsuleSolidColor;
        SettingsManager.SettingsChanged += OnSettingsChanged;
        SettingsManager.DesktopCardSettingsChanged += OnDesktopCardSettingsChanged;
        _displayMonitorService.MonitorsChanged += OnMonitorsChanged;
        _taskbarLengthConstraints.Changed += OnTaskbarLengthConstraintsChanged;
        _taskbarLengthConstraints.DirectionChanged += (_, _) => RefreshEffectiveOrientation();

        // 代码拼出来的文案不会随 XAML 的动态资源一起更新，因此在语言变化时重新通知一遍。
        // Text composed in code does not follow the XAML dynamic resources, so it is announced again when the language
        // changes.
        _localization.LanguageChanged += OnLanguageChanged;

        _displayMonitorService.Refresh();
        RefreshMonitorOptions();
        // 静置层组件列表是代码构建的（顺序与保留状态来自设置），构造函数里必须先填一次：本页其余属性都是直接读设置的
        // getter，只有它为空的唯一表现就是"打开设置页看到一份空列表"。
        // The rest-layer component list is built in code (its order and kept switches come from the settings), so it has to be filled once
        // here: every other property on this page is a getter that reads the settings directly, and leaving this one empty would show up
        // only as an empty list when the settings page is opened.
        RefreshRestComponentEntries();
    }

    /// <summary>
    /// 语言变化后重新取值：显示器名称是构建下拉框列表时拼出来的字符串，不会随绑定自己更新，因此列表重建一次；
    /// 空的属性名让 WPF 重读其余全部绑定，避免逐个列出属性名时漏掉一个而留下半页旧语言。
    /// Re-reads the composed strings after a language change: monitor names are built while the drop-down list is
    /// created and do not follow a binding on their own, so that list is rebuilt, and the empty property name makes WPF
    /// re-read every other binding instead of listing properties one by one and missing one.
    /// </summary>
    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        RefreshMonitorOptions();
        // 组件名与说明是构建列表项时取的语言快照，不会随空属性名的通知自己更新（列表实例没变，项的属性也没变），
        // 因此这里必须显式刷新一次，否则语言切换后这一列仍是旧语言。
        // The component names and descriptions are a language snapshot taken while the items were built and do not follow the empty-property
        // notification on their own (the list instance is unchanged and so are the items' properties), so this has to refresh explicitly;
        // otherwise the column would keep the previous language after a switch.
        RefreshRestComponentEntries();
        OnPropertyChanged(string.Empty);
    }

    [RelayCommand] private void SwitchToFullPanelMode() => SelectMode(DisplayModeSelection.FullPanel);
    [RelayCommand] private void SwitchToTaskbarMode() => SelectMode(DisplayModeSelection.Taskbar);
    [RelayCommand] private void SwitchToDynamicIslandMode() => SelectMode(DisplayModeSelection.DynamicIsland);
    [RelayCommand] private void SwitchToDesktopCardMode() => SelectMode(DisplayModeSelection.DesktopCard);
    [RelayCommand] private void SwitchToFloatingBallMode() => SelectMode(DisplayModeSelection.FloatingBall);
    [RelayCommand] private void ApplyCompactFullPanelPreset() => UpdateFullPanel(TaskbarFullPanelSettings.Compact);
    [RelayCommand] private void ApplyFullFullPanelPreset() => UpdateFullPanel(TaskbarFullPanelSettings.Full);

    /// <summary>从精选色板一键选定纯色胶囊背景。 / Selects a curated solid capsule background color and switches to SolidColor mode.</summary>
    [RelayCommand]
    private void SetCapsuleSolidColor(string? hex)
    {
        if (!ColorHex.TryParse(hex, out var color))
            return;

        var formatted = ColorHex.Format(color);
        ShowCapsuleSolidColorError = false;
        _capsuleSolidColorHex = formatted;
        OnPropertyChanged(nameof(CapsuleSolidColorHex));
        OnPropertyChanged(nameof(CapsuleSolidPreviewBrush));
        UpdateExperience(SettingsManager.Current.TaskbarExperience with
        {
            CapsuleBackgroundMode = CapsuleBackgroundMode.SolidColor,
            UseSystemCapsuleStyle = false,
            CapsuleSolidColor = formatted
        });
    }

    [RelayCommand]
    private void ResetTaskbarPosition()
    {
        EditCapsule(() =>
        {
            SettingsManager.Current.TaskbarExperience = SettingsManager.Current.TaskbarExperience with { TaskbarCornerEnabled = false };
            SettingsManager.Current.TaskbarDock = (TaskbarBarPosition.Auto, 0, null);
            SettingsManager.Current.TaskbarBarCrossAxisOffsetDip = 0;
        });
        OnPropertyChanged(nameof(TaskbarCrossAxisOffsetDip));
        OnPropertyChanged(nameof(CenterCapsule));
        OnPropertyChanged(nameof(TaskbarPosition));
        SettingsManager.RaiseLayoutSettingsChanged(CurrentWindowMode, Orientation);
    }

    private void SelectMode(DisplayModeSelection mode)
    {
        if (_selectedMode == mode) return;
        _selectedMode = mode;
        OnPropertyChanged(nameof(SelectedMode));
        OnPropertyChanged(nameof(IsFullPanelMode));
        OnPropertyChanged(nameof(IsTaskbarMode));
        OnPropertyChanged(nameof(IsDynamicIslandMode));
        OnPropertyChanged(nameof(IsDesktopCardMode));
        OnPropertyChanged(nameof(IsFloatingBallMode));
        OnPropertyChanged(nameof(IsUnimplementedMode));
    }

    private void UpdateExperience(TaskbarExperienceSettings value)
    {
        // 编辑其他对象时，隐藏的胶囊控件不能写回。 / Hidden capsule controls cannot change another surface.
        if (_isRefreshing || !IsTaskbarMode) return;
        _isUpdatingExperience = true;
        try
        {
            bool changedMode = value.CapsuleBackgroundMode != CapsuleBackgroundMode || value.UseSystemCapsuleStyle != UseSystemCapsuleStyle;
            EditCapsule(() => SettingsManager.SetTaskbarExperienceSettings(value.Normalize()));
            if (changedMode) DiscardSolidDraft();
        }
        finally
        {
            _isUpdatingExperience = false;
        }
        RaiseExperience();
    }

    private void UpdateHoverControls(TaskbarHoverControlsSettings controls) =>
        UpdateExperience(SettingsManager.Current.TaskbarExperience with { HoverControls = controls });

    private void UpdateNotification(TrackChangeNotificationSettings value)
    {
        if (_isRefreshing)
            return;

        SettingsManager.SetTrackChangeNotificationSettings(value.Normalize());
        RaiseNotification();
    }

    private void UpdateFullPanelGroup(FullPanelGroup group, bool visible)
    {
        if (_isRefreshing) return;
        var current = FullPanelSettings;
        var updated = group switch
        {
            FullPanelGroup.MediaInfo => current with { MediaInfoVisible = visible },
            FullPanelGroup.MediaControls => current with { MediaControlsVisible = visible },
            FullPanelGroup.AudioControls => current with { AudioControlsVisible = visible },
            _ => current
        };
        if (!updated.MediaInfoVisible && !updated.MediaControlsVisible &&
            !updated.AudioControlsVisible)
        {
            RaiseFullPanel();
            return;
        }
        UpdateFullPanel(updated);
    }

    private void UpdateFullPanel(TaskbarFullPanelSettings settings)
    {
        if (_isRefreshing || IsUnimplementedMode) return;
        var updated = SettingsManager.Current.TaskbarExperience with { FullPanel = settings.Normalize() };
        if (IsFullPanelMode)
            Edits.Edit(SettingsResetScope.FullPanel, () => SettingsManager.SetTaskbarExperienceSettings(updated));
        else
            UpdateExperience(updated);
    }

    private bool CanToggleFullPanelGroup(bool visible) => !visible || VisibleFullPanelGroupCount() > 1;

    private int VisibleFullPanelGroupCount()
    {
        var settings = FullPanelSettings;
        return (settings.MediaInfoVisible ? 1 : 0) +
               (settings.MediaControlsVisible ? 1 : 0) +
               (settings.AudioControlsVisible ? 1 : 0);
    }

    public void ResetDisplayModes() => SettingsManager.ResetDisplayModes();
    public void ResetExtraFeatures() => SettingsManager.ResetExtraFeatures();

    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        if (e.ResetScope is SettingsResetScope.DisplayModes or SettingsResetScope.DesktopCard or SettingsResetScope.FullPanel or SettingsResetScope.Layout or SettingsResetScope.All)
            RaiseAll();
        else if (e.ResetScope == SettingsResetScope.Appearance)
        {
            OnPropertyChanged(nameof(CapsuleHeightPercent));
            OnPropertyChanged(nameof(CapsuleFontPercent));
            OnPropertyChanged(nameof(AutomaticInk));
            OnPropertyChanged(nameof(PreviewTitleSize));
        }
        else if (e.PropertyName == nameof(AppSettings.CapsulePlacement))
            RaiseCapsulePlacement();
        else if (e.PropertyName == nameof(AppSettings.TaskbarBarEnabled))
        {
            OnPropertyChanged(nameof(IsCapsuleEnabled));
            OnPropertyChanged(nameof(FloatingCapsuleHint));
        }
        else if (e.PropertyName == nameof(AppSettings.TaskbarBarPositionLocked))
            OnPropertyChanged(nameof(IsTaskbarPositionLocked));
        else if (e.PropertyName == nameof(AppSettings.TaskbarBarAvoidIcons))
            OnPropertyChanged(nameof(IsTaskbarAvoidingIcons));
        else if (e.PropertyName == nameof(AppSettings.TaskbarBarCrossAxisOffsetDip))
            OnPropertyChanged(nameof(TaskbarCrossAxisOffsetDip));
        else if (e.PropertyName == nameof(AppSettings.Appearance))
            OnPropertyChanged(nameof(AutomaticInk));
        else if (e.PropertyName == nameof(AppSettings.FullPanelPresentation))
            RaiseFullPanel();
        else if (e.PropertyName == nameof(AppSettings.LayoutOrientationMode))
        {
            RefreshEffectiveOrientation();
            OnPropertyChanged(nameof(Orientation));
        }
        else if (e.ResetScope == SettingsResetScope.ExtraFeatures ||
                 e.PropertyName is nameof(AppSettings.SpectrumComponent) or nameof(AppSettings.LayoutThicknessScalePercent) or nameof(AppSettings.QQMusicFavorite))
        {
            OnPropertyChanged(nameof(CapsuleHeightPercent));
            RaiseWidthPreviewProperties();
            RefreshOrderVisibility();
        }
        else if (e is { ResetScope: null, PropertyName: null })
        {
            RaiseCapsulePlacement();
            RefreshMonitorOptions();
            OnPropertyChanged(nameof(Orientation));
            OnPropertyChanged(nameof(PreviewTitleSize));
            RefreshRestComponentEntries();
        }
        else if (e.PropertyName is nameof(AppSettings.Position) or nameof(AppSettings.TaskbarBarManualPadding)
                 or nameof(AppSettings.TaskbarBarSlotCenter) or nameof(AppSettings.MonitorDocks))
        {
            OnPropertyChanged(nameof(TaskbarPosition));
            OnPropertyChanged(nameof(CenterCapsule));
            OnPropertyChanged(nameof(TaskbarDockHint));
        }
        else if (!_isRefreshing && e.PropertyName is nameof(AppSettings.TaskbarTargetMonitorDeviceIds) or nameof(AppSettings.TaskbarTargetMonitorDeviceId))
            RefreshMonitorOptions();
        else if (!_isRefreshing && !_isUpdatingExperience && e.PropertyName == nameof(AppSettings.TaskbarExperience))
        {
            SyncSolidCapsuleColorFromSettings();
            RaiseExperience();
        }
    }

    private void OnDesktopCardSettingsChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(DesktopLayout));
        RefreshDesktopMaterial();
        OnPropertyChanged(nameof(CanHideDesktopArtwork));
        OnPropertyChanged(nameof(DesktopCardHideArtwork));
        OnPropertyChanged(nameof(DesktopCardAutoShowOnSecondaryFullscreen));
        OnPropertyChanged(nameof(DesktopCardAutoShowSecondaryCorner));
        OnPropertyChanged(nameof(SecondaryTargetSummary));
        OnPropertyChanged(nameof(SecondaryCornerHint));
    }

    private void SyncSolidCapsuleColorFromSettings()
    {
        var persisted = SettingsManager.Current.TaskbarExperience.Normalize().CapsuleSolidColor;
        if (!string.Equals(_capsuleSolidColorHex, persisted, StringComparison.OrdinalIgnoreCase))
        {
            _capsuleSolidColorHex = persisted;
            ShowCapsuleSolidColorError = false;
        }
    }

    private void OnMonitorsChanged(object? sender, EventArgs e) => RefreshMonitorOptions();

    private void RefreshEffectiveOrientation(IReadOnlyList<DisplayMonitorInfo>? monitors = null)
    {
        var next = _taskbarLengthConstraints.ResolveDirection(
            SettingsManager.Current, monitors ?? _displayMonitorService.GetMonitors());
        if (PreviewDirection == next) return;
        PreviewDirection = next;
        OnPropertyChanged(nameof(PreviewDirection));
        OnPropertyChanged(nameof(TaskbarCornerActive));
        OnPropertyChanged(nameof(CornerHidesBackground));
        OnPropertyChanged(nameof(CanShowCornerMaterial));
        OnPropertyChanged(nameof(CanSpinCapsuleArtwork));
        OnPropertyChanged(nameof(EffectiveOrientation));
        OnPropertyChanged(nameof(IsWideVertical));
        OnPropertyChanged(nameof(CanHideCapsuleArtwork));
        OnPropertyChanged(nameof(DockStartLabel));
        OnPropertyChanged(nameof(DockEndLabel));
        OnPropertyChanged(nameof(TaskbarDockHint));
        RefreshIdleLabels();
        RefreshOrderVisibility();
        RaiseWidthPreviewProperties();
    }

    private void OnTaskbarLengthConstraintsChanged(object? sender, EventArgs e)
    {
        RaiseWidthProperties();
        RefreshOrderVisibility();
    }

    private void RaiseWidthProperties()
    {
        OnPropertyChanged(nameof(FixedTaskbarLengthMinimum));
        OnPropertyChanged(nameof(FixedTaskbarLengthMaximum));
        OnPropertyChanged(nameof(FixedTaskbarLengthDip));
        OnPropertyChanged(nameof(CanAdjustFixedTaskbarLength));
        RaiseWidthPreviewProperties();
    }

    private void RaiseWidthPreviewProperties()
    {
        OnPropertyChanged(nameof(FixedTaskbarLengthNotice));
        OnPropertyChanged(nameof(FixedTaskbarLengthRangeText));
        OnPropertyChanged(nameof(TaskbarWidthPreviewDip));
    }

    private void RefreshMonitorOptions()
    {
        // 显示器名称在这里拼装成列表项，因此「主显示器」后缀由文案提供：它与媒体与通知页的显示器列表共用同一个键，
        // 两处必须逐字一致；中文用全角括号、英文需要一个空格，这个空格归文案所有，代码不猜语言。
        // Monitor names are composed into the list items here, so the "primary" suffix comes from the text registry under
        // the same key as the media-and-notifications monitor list, and the two have to match word for word. Chinese uses
        // full-width brackets while English needs a space, so that space belongs to the text rather than to code that would
        // have to guess the language.
        var primarySuffix = Translations.Get("Common.Monitor.PrimarySuffix");
        var disconnectedSuffix = Translations.Get("DisplayModes.Monitor.DisconnectedSuffix");
        var monitors = _displayMonitorService.GetMonitors();
        RefreshEffectiveOrientation(monitors);
        _hasHiddenTaskbar = monitors.Count == 0 || monitors.Any(m => m.MonitorArea == m.WorkArea);
        OnPropertyChanged(nameof(FloatingCapsuleHint));
        var availableOptions = monitors
            .Select((monitor, index) => new DisplayMonitorOption(
                monitor.DeviceId,
                $"{index + 1}. {monitor.DeviceName}{(monitor.IsPrimary ? primarySuffix : string.Empty)}",
                monitor.IsPrimary))
            .ToList();

        var options = availableOptions.ToList();

        var selectedTaskbarIds = ResolveConfiguredTaskbarSelection(monitors);
        var layout = DisplayMapLayout.Arrange(monitors);
        var taskbarOptions = availableOptions.Select((option, index) =>
        {
            var area = monitors[index].MonitorArea;
            var kind = option.IsPrimary ? "Primary" : area.Height > area.Width ? "Portrait" : "Landscape";
            return new TaskbarMonitorSelectionItem(option.DeviceId, option.DisplayName, option.IsPrimary,
                option.IsAvailable, selectedTaskbarIds.Contains(option.DeviceId))
            {
                Number = index + 1,
                MapBounds = layout.Length == 0 ? default : layout[index],
                Label = $"{index + 1}   {Translations.Get("DisplayModes.Monitor." + kind)}",
                Resolution = $"{area.Width:0} × {area.Height:0}",
                ShowOnlyLabel = Translations.Format("DisplayModes.Monitor.Only", index + 1)
            };
        }).ToList();
        MonitorMap = layout.Length == 0 ? [] : taskbarOptions.ToArray();

        static void AddDisconnected(
            List<DisplayMonitorOption> target,
            IReadOnlyList<DisplayMonitorOption> available,
            string? preferredId,
            string suffix,
            int index)
        {
            if (string.IsNullOrWhiteSpace(preferredId) ||
                available.Any(option => string.Equals(option.DeviceId, preferredId, StringComparison.OrdinalIgnoreCase)))
                return;

            target.Insert(index, new DisplayMonitorOption(
                preferredId,
                $"{preferredId}{suffix}",
                false,
                false));
        }

        AddDisconnected(options, availableOptions, NotificationSettings.FixedMonitorDeviceId, disconnectedSuffix, 0);
        foreach (var deviceId in selectedTaskbarIds.Where(deviceId =>
                     availableOptions.All(option => !string.Equals(option.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase))))
        {
            string label = Translations.Get("DisplayModes.Monitor.Offline");
            int start = deviceId.LastIndexOf("DISPLAY", StringComparison.OrdinalIgnoreCase);
            if (start >= 0 && int.TryParse(deviceId[(start + 7)..], out int number))
                label = $"{number}   {label}";
            taskbarOptions.Add(new TaskbarMonitorSelectionItem(
                deviceId, $"{deviceId}{disconnectedSuffix}", false, false, true) { Label = label });
        }

        foreach (var option in _taskbarMonitorOptions)
            option.SelectionChanged -= OnTaskbarMonitorSelectionChanged;
        foreach (var option in taskbarOptions)
            option.SelectionChanged += OnTaskbarMonitorSelectionChanged;

        _monitorOptions = options;
        _taskbarMonitorOptions = taskbarOptions;
        var secondary = FullscreenSecondaryCardPolicy.SelectSecondaryMonitor(monitors);
        _secondaryMonitor = secondary is null ? null
            : taskbarOptions.FirstOrDefault(item => item.IsAvailable && item.DeviceId == secondary.DeviceId);
        OnPropertyChanged(nameof(SecondaryTargetSummary));
        OnPropertyChanged(nameof(SecondaryCornerHint));
        UpdateTaskbarMonitorToggleState();
        OnPropertyChanged(nameof(MonitorOptions));
        OnPropertyChanged(nameof(TaskbarMonitorOptions));
        OnPropertyChanged(nameof(MonitorMap));
        OnPropertyChanged(nameof(HasMonitorMap));
        OnPropertyChanged(nameof(MonitorPickerHint));
        OnPropertyChanged(nameof(TrackChangeNotificationFixedMonitorDeviceId));
    }

    private HashSet<string> ResolveConfiguredTaskbarSelection(IReadOnlyList<DisplayMonitorInfo> monitors)
    {
        var selected = (SettingsManager.Current.TaskbarTargetMonitorDeviceIds ?? [])
            .Where(deviceId => !string.IsNullOrWhiteSpace(deviceId))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (selected.Count > 0)
            return selected;

        var legacy = SettingsManager.Current.TaskbarTargetMonitorDeviceId;
        if (TaskbarTargetPolicy.IsLegacyAllTaskbars(legacy))
            selected.UnionWith(monitors.Select(monitor => monitor.DeviceId));
        else if (!string.IsNullOrWhiteSpace(legacy))
            selected.Add(legacy);
        else if (_displayMonitorService.ResolveFixedMonitor(null) is { } primary)
            selected.Add(primary.DeviceId);
        return selected;
    }

    internal void ShowOnlyOnMonitor(TaskbarMonitorSelectionItem target)
    {
        if (_isRefreshing || !IsTaskbarMode || !target.IsAvailable || !_taskbarMonitorOptions.Contains(target))
            return;
        if (target.IsSelected && _taskbarMonitorOptions.Count(option => option.IsSelected) == 1)
            return;
        ApplyMonitorSelection([target]);
    }

    private void OnTaskbarMonitorSelectionChanged(TaskbarMonitorSelectionItem changed)
    {
        if (_isRefreshing)
            return;

        var selected = _taskbarMonitorOptions.Where(option => option.IsSelected).ToArray();
        if (selected.Length == 0)
        {
            _isRefreshing = true;
            try { changed.IsSelected = true; }
            finally { _isRefreshing = false; }
            return;
        }

        ApplyMonitorSelection(selected);
    }

    private void ApplyMonitorSelection(IReadOnlyList<TaskbarMonitorSelectionItem> selected)
    {
        var deviceIds = selected.Select(option => option.DeviceId).ToArray();
        var current = SettingsManager.Current.TaskbarTargetMonitorDeviceIds ?? [];
        _isRefreshing = true;
        try
        {
            foreach (var option in _taskbarMonitorOptions)
                option.IsSelected = selected.Contains(option);
            Edits.Edit(SettingsResetScope.DisplayModes, () =>
            {
                if (!current.SequenceEqual(deviceIds, StringComparer.OrdinalIgnoreCase))
                    SettingsManager.Current.TaskbarTargetMonitorDeviceIds = deviceIds;
                SettingsManager.Current.TaskbarTargetMonitorDeviceId = null;
            });
        }
        finally
        {
            _isRefreshing = false;
        }
        UpdateTaskbarMonitorToggleState();
        RefreshEffectiveOrientation();
    }

    private void UpdateTaskbarMonitorToggleState()
    {
        var selectedCount = _taskbarMonitorOptions.Count(option => option.IsSelected);
        foreach (var option in _taskbarMonitorOptions)
            option.CanToggle = !option.IsSelected || selectedCount > 1;
        OnPropertyChanged(nameof(UsesPrimaryFallback));
    }

    private void RaiseAll()
    {
        _isRefreshing = true;
        try
        {
            OnPropertyChanged(nameof(CanHideCapsuleArtwork));
            OnPropertyChanged(nameof(DesktopLayout));
            RefreshDesktopMaterial();
            OnPropertyChanged(nameof(CanHideDesktopArtwork));
            RaiseCapsulePlacement();
            OnPropertyChanged(nameof(IsTaskbarMode)); OnPropertyChanged(nameof(IsDynamicIslandMode));
            OnPropertyChanged(nameof(IsDesktopCardMode)); OnPropertyChanged(nameof(IsFloatingBallMode)); OnPropertyChanged(nameof(IsUnimplementedMode));
            OnPropertyChanged(nameof(DynamicIslandBackgroundMode)); OnPropertyChanged(nameof(DynamicIslandEdge));
            OnPropertyChanged(nameof(IslandSurfaceStyle)); OnPropertyChanged(nameof(IslandSurfaceOpacityPercent));
            OnPropertyChanged(nameof(IslandSurfaceCornerRadiusDip));
            SyncSolidCapsuleColorFromSettings();
            OnPropertyChanged(nameof(IsCapsuleEnabled));
            OnPropertyChanged(nameof(TaskbarDockHint));
            OnPropertyChanged(nameof(DockStartLabel));
            OnPropertyChanged(nameof(DockEndLabel));
            RaiseExperience(); OnPropertyChanged(nameof(Orientation)); OnPropertyChanged(nameof(TaskbarPosition)); OnPropertyChanged(nameof(IsTaskbarPositionLocked));
            OnPropertyChanged(nameof(IsTaskbarAvoidingIcons)); OnPropertyChanged(nameof(TaskbarCrossAxisOffsetDip));
            OnPropertyChanged(nameof(DesktopCardHideArtwork));
            OnPropertyChanged(nameof(DesktopCardAutoShowOnSecondaryFullscreen));
            OnPropertyChanged(nameof(DesktopCardAutoShowSecondaryCorner));
            RefreshMonitorOptions();
            RaiseNotification();
        }
        finally { _isRefreshing = false; }
    }

    private void RaiseExperience()
    {
        OnPropertyChanged(nameof(HoverLayerEnabled)); OnPropertyChanged(nameof(FullLayerEnabled));
        OnPropertyChanged(nameof(Density));
        OnPropertyChanged(nameof(MediaTextAlignment));
        OnPropertyChanged(nameof(PreviewTextAlignment));
        OnPropertyChanged(nameof(PreviewTitleSize));
        OnPropertyChanged(nameof(FullPanelEntryVisible));
        OnPropertyChanged(nameof(RestProgressVisible));
        OnPropertyChanged(nameof(RhythmModeEnabled));
        OnPropertyChanged(nameof(CapsuleBackgroundMode));
        OnPropertyChanged(nameof(UseSystemCapsuleStyle));
        OnPropertyChanged(nameof(SelectedCapsuleMaterial));
        OnPropertyChanged(nameof(IsFrostedCapsuleBackground));
        OnPropertyChanged(nameof(CapsuleFrostedIntensityPercent));
        OnPropertyChanged(nameof(CapsuleFrostedIntensityText));
        OnPropertyChanged(nameof(IsAlbumCapsuleBackground));
        OnPropertyChanged(nameof(CapsuleAlbumOpacityPercent));
        OnPropertyChanged(nameof(CapsuleAlbumOpacityText));
        OnPropertyChanged(nameof(IsSolidCapsuleBackground));
        OnPropertyChanged(nameof(CapsuleSolidColorHex));
        OnPropertyChanged(nameof(CapsuleSolidPreviewBrush));
        OnPropertyChanged(nameof(CapsuleSolidOpacityPercent));
        OnPropertyChanged(nameof(CapsuleSolidOpacityText));
        OnPropertyChanged(nameof(CapsuleRimLightEnabled));
        OnPropertyChanged(nameof(CapsuleRimLightInEfficiency));
        OnPropertyChanged(nameof(TaskbarCornerEnabled));
        OnPropertyChanged(nameof(TaskbarCornerActive));
        OnPropertyChanged(nameof(CanShowCornerMaterial));
        RaiseCapsuleAppearance();
        OnPropertyChanged(nameof(FullscreenCapsuleClickable));
        OnPropertyChanged(nameof(GameModeEnabled));
        OnPropertyChanged(nameof(FullscreenStyleIndex));
        OnPropertyChanged(nameof(ShowPersistentControls));
        OnPropertyChanged(nameof(FullscreenClickHint));
        OnPropertyChanged(nameof(FullscreenStyleHint));
        OnPropertyChanged(nameof(FullscreenScopeHint));
        OnPropertyChanged(nameof(ShowFullscreenOptions));
        OnPropertyChanged(nameof(FullscreenScopeIndex));
        OnPropertyChanged(nameof(FullscreenTimingIndex));
        OnPropertyChanged(nameof(FullscreenCapsuleMotion));
        OnPropertyChanged(nameof(FullscreenTimingHint));
        OnPropertyChanged(nameof(FullscreenCapsulePositionIndex));
        OnPropertyChanged(nameof(FloatingCapsuleEnabled));
        OnPropertyChanged(nameof(FloatingCapsuleHint));
        OnPropertyChanged(nameof(CapsuleProgressSeekEnabled));
        OnPropertyChanged(nameof(CapsuleMotionMode));
        OnPropertyChanged(nameof(IsKineticStageMode));
        OnPropertyChanged(nameof(IsQuietCapsuleMode));
        OnPropertyChanged(nameof(CapsuleMotionIntensityPercent));
        OnPropertyChanged(nameof(CapsuleMotionIntensityText));
        OnPropertyChanged(nameof(SpectrumVisible));
        OnPropertyChanged(nameof(MediaControlsVisible));
        OnPropertyChanged(nameof(FavoriteVisible));
        OnPropertyChanged(nameof(HideCapsuleArtwork));
        OnPropertyChanged(nameof(CapsuleArtworkScalePercent));
        OnPropertyChanged(nameof(CapsuleArtworkStatic));
        OnPropertyChanged(nameof(CapsuleLyricsItalic));
        OnPropertyChanged(nameof(PerformanceVisible));
        OnPropertyChanged(nameof(HoverPlayPauseVisible)); OnPropertyChanged(nameof(HoverPreviousNextVisible));
        OnPropertyChanged(nameof(HoverOutputDeviceVisible)); OnPropertyChanged(nameof(HoverAudioControlVisible));
        OnPropertyChanged(nameof(HoverProgressVisible));
        OnPropertyChanged(nameof(ComponentSpacingDip));
        OnPropertyChanged(nameof(TaskbarWidthMode)); OnPropertyChanged(nameof(UsesFixedTaskbarLength));
        RaiseWidthProperties();
        OnPropertyChanged(nameof(RestOutputDeviceVisible)); OnPropertyChanged(nameof(RestVolumeVisible));
        // 顺序列表与"没有媒体时显示"列表是两份内容，重建它们同时刷新了两者（也在语言变化后重取显示名）。
        // The order list and the "shown without media" list are the two contents, and rebuilding them refreshes both (and re-reads the display
        // names after a language change).
        RefreshRestComponentEntries();
        RaiseFullPanel();
    }

    private void RaiseNotification()
    {
        OnPropertyChanged(nameof(TrackChangeNotificationEnabled));
        OnPropertyChanged(nameof(ShowTrackChangeNotificationWhenFullscreen));
        OnPropertyChanged(nameof(TrackChangeNotificationDurationSeconds));
        OnPropertyChanged(nameof(TrackChangeNotificationPosition));
        OnPropertyChanged(nameof(TrackChangeNotificationTargetMode));
        OnPropertyChanged(nameof(TrackChangeNotificationFixedMonitorDeviceId));
        OnPropertyChanged(nameof(CanSelectTrackChangeNotificationMonitor));
    }

    private TrackChangeNotificationSettings NotificationSettings =>
        SettingsManager.Current.TrackChangeNotification.Normalize();

    private void RaiseFullPanel()
    {
        OnPropertyChanged(nameof(CardLayout));
        OnPropertyChanged(nameof(CardTheme));
        OnPropertyChanged(nameof(CardCompact));
        OnPropertyChanged(nameof(CardStayOpen));
        OnPropertyChanged(nameof(CardHideArtwork));
        OnPropertyChanged(nameof(FullPanelMediaInfoVisible));
        OnPropertyChanged(nameof(FullPanelMediaControlsVisible));
        OnPropertyChanged(nameof(FullPanelAudioControlsVisible));
        OnPropertyChanged(nameof(CanToggleFullPanelMediaInfo));
        OnPropertyChanged(nameof(CanToggleFullPanelMediaControls));
        OnPropertyChanged(nameof(CanToggleFullPanelAudioControls));
        OnPropertyChanged(nameof(FullPanelLayoutStatus));
    }

    private enum FullPanelGroup
    {
        MediaInfo,
        MediaControls,
        AudioControls
    }
}
