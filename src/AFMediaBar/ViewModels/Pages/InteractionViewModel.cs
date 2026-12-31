using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Resources;
using AFMediaBar.Classes.Settings;

namespace AFMediaBar.ViewModels.Pages;

/// <summary>任务栏静置内容与托盘图标的点击、滚轮结果绑定。 / Click and wheel-result bindings for taskbar rest content and the tray icon.</summary>
public partial class InteractionViewModel : ObservableObject
{
    private readonly LocalizationService _localization;
    private readonly IDisplayMonitorService _monitors;
    private readonly TaskbarLengthConstraintsService _taskbar;

    public bool OpenPlayerOnCoverClick
    {
        get => Current.OpenPlayerOnCoverClick;
        set => Update(Current with { OpenPlayerOnCoverClick = value });
    }

    public bool WholeCapsuleClick
    {
        get => Current.WholeCapsuleClick;
        set => UpdateClick(Current with { WholeCapsuleClick = value }, value ? CapsuleAction : PlayerClickAction.Disabled);
    }

    public bool SeparateClicks => !WholeCapsuleClick;

    public bool CloseOnSecondClick
    {
        get => Current.CloseOnSecondClick;
        set => Update(Current with { CloseOnSecondClick = value });
    }

    public PlayerClickAction CapsuleAction
    {
        get => Current.CapsuleAction;
        set => UpdateClick(Current with { CapsuleAction = value }, value);
    }

    public PlayerClickAction GapAction
    {
        get => Current.GapAction;
        set => UpdateClick(Current with { GapAction = value }, value);
    }

    public PlayerClickAction SpectrumAction
    {
        get => Current.SpectrumAction;
        set => UpdateClick(Current with { SpectrumAction = value }, value);
    }

    public PlayerClickAction ArtworkClickAction
    {
        get => Current.ArtworkClickAction;
        set => UpdateClick(Current with { ArtworkClickAction = value }, value);
    }

    public PlayerClickAction TextClickAction
    {
        get => Current.TextClickAction;
        set => UpdateClick(Current with { TextClickAction = value }, value);
    }

    public bool PanelDisabled => !SettingsManager.Current.TaskbarExperience.FullLayerEnabled;
    public string CoverClickPreview => OpenPlayerOnCoverClick
        ? Translations.Get("Interaction.CoverPlayer.Preview")
        : PreviewClick(PlayerClickBindingPolicy.CapsuleRegion.Artwork);
    public string TextClickPreview => PreviewClick(PlayerClickBindingPolicy.CapsuleRegion.Text);

    private string PreviewClick(PlayerClickBindingPolicy.CapsuleRegion region) =>
        Translations.Get(PlayerClickBindingPolicy.ResolveCapsule(Current, region, !PanelDisabled) switch
        {
            PlayerClickAction.ActivateSource => "Common.ActivateSourceApplication",
            PlayerClickAction.OpenFullPanel => "Common.OpenFullPanel",
            PlayerClickAction.OpenFullscreenLyrics => "Panel.Utility.FullscreenLyrics",
            PlayerClickAction.TogglePlayPause => "Common.PlayPause",
            _ => "Interaction.Disabled"
        });

    private void UpdateClick(GlobalInteractionSettings next, PlayerClickAction action)
    {
        if (next == Current) return;
        if (action == PlayerClickAction.OpenFullPanel && PanelDisabled)
            SettingsManager.SetTaskbarExperienceSettings(SettingsManager.Current.TaskbarExperience with { FullLayerEnabled = true });
        Update(next);
    }

    public WheelAction PrimaryWheelAction
    {
        get => Current.PrimaryWheelAction;
        set => Update(Current with { PrimaryWheelAction = value });
    }

    public InteractionModifier Modifier
    {
        get => Current.Modifier;
        set => Update(Current with { Modifier = value });
    }

    public WheelAction ChordWheelAction
    {
        get => Current.ChordWheelAction;
        set => Update(Current with { ChordWheelAction = value });
    }

    /// <summary>
    /// 滚轮操作提示开关：关闭后悬停不再显示"当前滚轮动作是什么"的气泡。存的是
    /// DisableWheelHints（禁用方向），界面语义取反——旧设置文件缺字段时保持升级前的"开启"。
    /// The wheel-hint toggle: off stops the hover bubble that announces the current wheel action. Settings
    /// store DisableWheelHints (the disabled direction) and the interface inverts it — an old settings file
    /// missing the field keeps the pre-feature "on".
    /// </summary>
    public bool WheelHintsEnabled
    {
        get => !Current.DisableWheelHints;
        set => Update(Current with { DisableWheelHints = !value });
    }

    public bool TrayTrackPreviewEnabled
    {
        get => !Current.HideTrayTrackPreview;
        set => Update(Current with { HideTrayTrackPreview = !value });
    }

    public bool CapsuleTrackPreviewEnabled
    {
        get => !Current.HideCapsuleTrackPreview;
        set => Update(Current with { HideCapsuleTrackPreview = !value });
    }

    public bool KeepTaskbarCapsuleEnabled
    {
        get => !Current.HideTaskbarWhenFloating;
        set => Update(Current with { HideTaskbarWhenFloating = !value });
    }

    public bool DesktopPointerAvoidanceEnabled
    {
        get => Current.AvoidPointerOnDesktop;
        set => Update(Current with { AvoidPointerOnDesktop = value });
    }

    public bool DesktopCardPositionLocked
    {
        get => Current.DesktopCardPositionLocked;
        set => Update(Current with { DesktopCardPositionLocked = value });
    }

    public bool DesktopCardClickThrough
    {
        get => Current.DesktopCardClickThrough;
        set => Update(Current with { DesktopCardClickThrough = value });
    }

    public bool FocusKeepScreenOn
    {
        get => Current.FocusKeepScreenOn;
        set => Update(Current with { FocusKeepScreenOn = value });
    }

    public bool ShiftRightClickSettingsEnabled
    {
        get => !Current.UseMenuOnShiftRightClick;
        set => Update(Current with { UseMenuOnShiftRightClick = !value });
    }

    public TrayClickAction TrayClickAction
    {
        get => Current.TrayClickAction;
        set => Update(Current with { TrayClickAction = value });
    }

    public TrayWheelBehavior TrayPrimaryWheelAction
    {
        get => Current.TrayPrimaryWheelAction;
        set => Update(Current with { TrayPrimaryWheelAction = value });
    }

    public TrayWheelBehavior TrayChordWheelAction
    {
        get => Current.TrayChordWheelAction;
        set => Update(Current with { TrayChordWheelAction = value });
    }

    internal static string? FindHiddenTarget(AppSettings settings, LayoutOrientationMode? direction = null,
        bool wideVertical = false, bool noRoom = false)
    {
        if (!settings.TaskbarBarEnabled) return "DisplayModes.Placement.Row.Enabled.Title";
        if (noRoom) return "DisplayModes.Placement.Row.Position.Title";
        // 竖向连接时封面始终显示。 / Connected vertical layouts always show artwork.
        if ((direction ?? settings.LayoutOrientationMode) == LayoutOrientationMode.Vertical)
            return wideVertical ? null : "DisplayModes.Placement.Row.Orientation.Title";
        return settings.TaskbarExperience.HideCapsuleArtwork ? "DisplayModes.Rest.Row.HideArtwork.Title" : null;
    }

    internal string? HiddenTargetKey { get; private set; }
    public bool HasHiddenTarget => HiddenTargetKey != null;
    public string HiddenTargetLabel => HiddenTargetKey switch
    {
        "DisplayModes.Placement.Row.Enabled.Title" => Translations.Get("Interaction.Hidden.Capsule"),
        "DisplayModes.Placement.Row.Position.Title" => Translations.Get("Interaction.Hidden.NoRoom"),
        "DisplayModes.Placement.Row.Orientation.Title" => Translations.Get("Interaction.Hidden.Text"),
        "DisplayModes.Rest.Row.HideArtwork.Title" => Translations.Get("Interaction.Hidden.Cover"),
        _ => string.Empty
    };

    public string PrimaryWheelGuide => DescribeWheel(PrimaryWheelAction);
    public string ChordWheelGuide => DescribeWheel(ChordWheelAction);
    public string TrayPrimaryWheelGuide => DescribeWheel(TrayPrimaryWheelAction);
    public string TrayChordWheelGuide => DescribeWheel(TrayChordWheelAction);

    internal static string DescribeWheel(TrayWheelBehavior action) => DescribeWheel(action switch
    {
        TrayWheelBehavior.SwitchOutputDevice => WheelAction.OutputDevice,
        TrayWheelBehavior.AdjustVolume => WheelAction.CurrentApplicationVolume,
        _ => WheelAction.Disabled
    });

    internal static string DescribeWheel(WheelAction action) => action switch
    {
        WheelAction.PreviousNext => Translations.Get("Interaction.Guide.Track"),
        WheelAction.SwitchMediaSource => Translations.Get("Interaction.Guide.Player"),
        WheelAction.OutputDevice => Translations.Format("Interaction.Guide.Device",
            AudioApplyPolicy.OutputDevicePreviewDelayMilliseconds / 1000d),
        WheelAction.CurrentApplicationVolume => Translations.Format("Interaction.Guide.Volume",
            AudioApplyPolicy.MediaVolumeStepPercent),
        _ => Translations.Get("Interaction.Guide.None")
    };

    private static GlobalInteractionSettings Current => SettingsManager.Current.Interaction;

    /// <summary>
    /// 单例随设置、界面语言、目标屏和任务栏方向的变化更新操作提示。
    /// The singleton refreshes action hints when settings, language, target displays or taskbar orientation change.
    /// </summary>
    /// <param name="localization">界面语言服务：本页在它变化后刷新自己产出的文案。/ The interface-language service, whose change this page follows to refresh its own text.</param>
    /// <param name="monitors">目标显示器及可用状态。/ Available taskbar targets.</param>
    /// <param name="taskbar">实际任务栏方向及宽度。/ Reported taskbar orientation and width.</param>
    public InteractionViewModel(LocalizationService localization, IDisplayMonitorService monitors, TaskbarLengthConstraintsService taskbar)
    {
        _localization = localization;
        _monitors = monitors;
        _taskbar = taskbar;
        SettingsManager.SettingsChanged += OnSettingsChanged;
        _localization.LanguageChanged += OnLanguageChanged;
        _monitors.MonitorsChanged += (_, _) => RefreshHiddenTarget();
        _taskbar.DirectionChanged += (_, _) => RefreshHiddenTarget();
        RefreshHiddenTarget();
    }

    private void OnLanguageChanged(object? sender, EventArgs e) => OnPropertyChanged(string.Empty);

    private void Update(GlobalInteractionSettings settings)
    {
        SettingsManager.SetInteractionSettings(settings.Normalize());
    }

    public void ResetInteraction() => SettingsManager.ResetInteraction();

    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        // A tray recovery updates the same settings while this page can still be open.
        if (e.PropertyName is null or nameof(AppSettings.Interaction) ||
            e.ResetScope is SettingsResetScope.Interaction or SettingsResetScope.All)
            RaiseAll();
        if (e.PropertyName is null or nameof(AppSettings.TaskbarExperience) or nameof(AppSettings.Interaction))
        {
            OnPropertyChanged(nameof(PanelDisabled));
            OnPropertyChanged(nameof(CoverClickPreview));
            OnPropertyChanged(nameof(TextClickPreview));
        }
        if (e.PropertyName is null or nameof(AppSettings.TaskbarBarEnabled) or nameof(AppSettings.LayoutOrientationMode)
            or nameof(AppSettings.TaskbarExperience) or nameof(AppSettings.TaskbarTargetMonitorDeviceIds)
            or nameof(AppSettings.TaskbarTargetMonitorDeviceId))
            RefreshHiddenTarget();
    }

    private void RefreshHiddenTarget()
    {
        var settings = SettingsManager.Current;
        var layout = _taskbar.ResolveDirection(settings, _monitors.GetMonitors());
        var key = FindHiddenTarget(settings, layout.Orientation, layout.WideVertical, layout.NoRoom);
        if (key == HiddenTargetKey) return;
        HiddenTargetKey = key;
        OnPropertyChanged(nameof(HasHiddenTarget));
        OnPropertyChanged(nameof(HiddenTargetLabel));
    }

    private void RaiseAll()
    {
        OnPropertyChanged(nameof(WheelHintsEnabled));
        OnPropertyChanged(nameof(WholeCapsuleClick));
        OnPropertyChanged(nameof(SeparateClicks));
        OnPropertyChanged(nameof(OpenPlayerOnCoverClick));
        OnPropertyChanged(nameof(CloseOnSecondClick));
        OnPropertyChanged(nameof(CapsuleAction));
        OnPropertyChanged(nameof(GapAction));
        OnPropertyChanged(nameof(SpectrumAction));
        OnPropertyChanged(nameof(ArtworkClickAction));
        OnPropertyChanged(nameof(TextClickAction));
        OnPropertyChanged(nameof(PrimaryWheelAction));
        OnPropertyChanged(nameof(Modifier));
        OnPropertyChanged(nameof(ChordWheelAction));
        OnPropertyChanged(nameof(TrayClickAction));
        OnPropertyChanged(nameof(TrayTrackPreviewEnabled));
        OnPropertyChanged(nameof(CapsuleTrackPreviewEnabled));
        OnPropertyChanged(nameof(KeepTaskbarCapsuleEnabled));
        OnPropertyChanged(nameof(DesktopPointerAvoidanceEnabled));
        OnPropertyChanged(nameof(DesktopCardPositionLocked));
        OnPropertyChanged(nameof(DesktopCardClickThrough));
        OnPropertyChanged(nameof(FocusKeepScreenOn));
        OnPropertyChanged(nameof(ShiftRightClickSettingsEnabled));
        OnPropertyChanged(nameof(TrayPrimaryWheelAction));
        OnPropertyChanged(nameof(TrayChordWheelAction));
        OnPropertyChanged(nameof(PrimaryWheelGuide));
        OnPropertyChanged(nameof(ChordWheelGuide));
        OnPropertyChanged(nameof(TrayPrimaryWheelGuide));
        OnPropertyChanged(nameof(TrayChordWheelGuide));
    }
}
