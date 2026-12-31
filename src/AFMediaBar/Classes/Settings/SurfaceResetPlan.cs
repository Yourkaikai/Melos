namespace AFMediaBar.Classes.Settings;

/// <summary>
/// 只列出将改变的分组。确认时重新检查选中的分组，其余设置始终取最新值。
/// Lists only changed groups and validates the selected ones against the latest settings on confirmation.
/// </summary>
internal sealed class SurfaceResetPlan
{
    internal sealed class Group(string labelKey, Action<AppSettings, AppSettings> copy)
    {
        internal string LabelKey { get; } = labelKey;
        internal bool Selected { get; set; } = true;
        internal void Copy(AppSettings to, AppSettings from) => copy(to, from);
    }

    private readonly AppSettings _before = SettingsManager.Current.Clone();
    private readonly AppSettings? _personal = SettingsManager.UserDefaults;
    private readonly AppSettings _defaults;
    private readonly List<Group> _groups = [];

    internal SettingsResetScope Scope { get; }
    internal IReadOnlyList<Group> Groups => _groups;
    internal bool HasSelection => _groups.Any(group => group.Selected);

    internal SurfaceResetPlan(SettingsResetScope scope)
    {
        Scope = scope;
        _defaults = SettingsResetPolicy.RestoreSurface(scope, _before, _personal ?? new AppSettings());
        switch (scope)
        {
            case SettingsResetScope.DisplayModes: AddCapsuleGroups(); break;
            case SettingsResetScope.FullPanel: AddPlayerGroups(); break;
            case SettingsResetScope.DesktopCard: AddDesktopGroups(); break;
            default: throw new ArgumentOutOfRangeException(nameof(scope));
        }
    }

    internal AppSettings? GetConfirmedSettings()
    {
        if (!HasSelection || !ReferenceEquals(SettingsManager.UserDefaults, _personal)) return null;

        var current = SettingsManager.Current;
        var next = current.Clone();
        foreach (var group in Groups)
            if (group.Selected) group.Copy(next, _before);
        // A drag, a card resize or a recovered settings file can change the item under review.
        // Unselected groups are allowed to change and never get copied from the old snapshot.
        if (SettingsResetPolicy.CanRestoreSurface(Scope, current, next)) return null;
        foreach (var group in Groups)
            if (group.Selected) group.Copy(next, _defaults);
        return next;
    }

    private void Add(string key, Action<AppSettings, AppSettings> copy)
    {
        var trial = _before.Clone();
        copy(trial, _defaults);
        if (SettingsResetPolicy.CanRestoreSurface(Scope, _before, trial))
            _groups.Add(new Group(key, copy));
    }

    private void AddCapsuleGroups()
    {
        void Capsule(string key, Func<TaskbarExperienceSettings, TaskbarExperienceSettings, TaskbarExperienceSettings> apply) =>
            Add(key, (a, b) => a.TaskbarExperience = apply(a.TaskbarExperience, b.TaskbarExperience));

        Capsule("Settings.Capsule.Taskbar", (a, b) => a with
        {
            GameModeEnabled = b.GameModeEnabled,
            GameCapsulePosition = b.GameCapsulePosition,
            GameCapsule = b.GameCapsule,
            FullscreenCapsuleEnabled = b.FullscreenCapsuleEnabled,
            FullscreenCapsuleClickable = b.FullscreenCapsuleClickable,
            FullscreenCapsuleKeepPaused = b.FullscreenCapsuleKeepPaused,
            FullscreenCapsuleMotion = b.FullscreenCapsuleMotion,
            FullscreenCapsuleCompact = b.FullscreenCapsuleCompact,
            FullscreenPosition = b.FullscreenPosition,
            TaskbarCornerEnabled = b.TaskbarCornerEnabled,
            FillCornerHeight = b.FillCornerHeight, ShowCornerBackground = b.ShowCornerBackground,
            Shape = b.Shape, ShapeRadius = b.ShapeRadius, AutoShapeEdges = b.AutoShapeEdges,
            FloatingCapsuleEnabled = b.FloatingCapsuleEnabled,
            FloatingCapsuleLocked = b.FloatingCapsuleLocked,
            FloatingCapsulePosition = b.FloatingCapsulePosition,
            FloatingCapsuleWidth = b.FloatingCapsuleWidth,
            FloatingCapsuleOpacityPercent = b.FloatingCapsuleOpacityPercent,
            LengthMode = b.LengthMode, FixedLengthDip = b.FixedLengthDip, CapsuleBackgroundMode = b.CapsuleBackgroundMode,
            UseSystemCapsuleStyle = b.UseSystemCapsuleStyle,
            CapsuleFrostedIntensityPercent = b.CapsuleFrostedIntensityPercent, CapsuleAlbumOpacityPercent = b.CapsuleAlbumOpacityPercent,
            CapsuleSolidColor = b.CapsuleSolidColor, CapsuleSolidOpacityPercent = b.CapsuleSolidOpacityPercent
        });
        Capsule("Settings.Capsule.Progress", (a, b) => a with
        {
            RestProgressVisible = b.RestProgressVisible, CapsuleProgressSeekEnabled = b.CapsuleProgressSeekEnabled,
            FullLayerEnabled = b.FullLayerEnabled, FullPanelEntryVisible = b.FullPanelEntryVisible
        });
        Capsule("Settings.Capsule.Content", (a, b) => a with
        {
            HideCapsuleArtwork = b.HideCapsuleArtwork, MediaTextAlignment = b.MediaTextAlignment,
            CapsuleArtworkScalePercent = b.CapsuleArtworkScalePercent, CapsuleArtworkStatic = b.CapsuleArtworkStatic,
            CapsuleLyricsItalic = b.CapsuleLyricsItalic, RoundedCapsuleArtwork = b.RoundedCapsuleArtwork,
            ScrollLongTitles = b.ScrollLongTitles,
            InkMode = b.InkMode, InkHex = b.InkHex, FollowAlbumInk = b.FollowAlbumInk,
            MediaControlsVisible = b.MediaControlsVisible, OutputDeviceVisible = b.OutputDeviceVisible,
            VolumeVisible = b.VolumeVisible, FavoriteVisible = b.FavoriteVisible
        });
        Capsule("Settings.Capsule.Arrangement", (a, b) => a with
        {
            ComponentSpacingDip = b.ComponentSpacingDip, Density = b.Density, ContentLayout = b.ContentLayout,
            RestComponentOrder = b.RestComponentOrder
        });
        Capsule("Settings.Capsule.Idle", (a, b) => a with { IdleComponents = b.IdleComponents });
        Capsule("Settings.Capsule.Effects", (a, b) => a with
        {
            CapsuleRimLightEnabled = b.CapsuleRimLightEnabled,
            CapsuleRimLightInEfficiency = b.CapsuleRimLightInEfficiency, CapsuleMotionMode = b.CapsuleMotionMode,
            RhythmModeEnabled = b.RhythmModeEnabled, CapsuleMotionIntensityPercent = b.CapsuleMotionIntensityPercent
        });
        Add("Settings.Reset.Monitors", (a, b) =>
        {
            a.TaskbarTargetMonitorDeviceIds = b.TaskbarTargetMonitorDeviceIds;
            a.TaskbarTargetMonitorDeviceId = b.TaskbarTargetMonitorDeviceId;
        });
        Add("Common.Group.ScreenAndPlacement", (a, b) =>
        {
            a.CapsulePlacement = b.CapsulePlacement;
            a.LayoutOrientationMode = b.LayoutOrientationMode;
            a.TaskbarDock = b.TaskbarDock;
            a.MonitorDocks = b.MonitorDocks;
            a.DynamicIslandLeft = b.DynamicIslandLeft;
            a.DynamicIslandTop = b.DynamicIslandTop;
            a.DynamicIslandEdge = b.DynamicIslandEdge;
            a.DynamicIslandEdgeDocked = b.DynamicIslandEdgeDocked;
            a.DynamicIslandBackgroundMode = b.DynamicIslandBackgroundMode;
            a.TaskbarBarCrossAxisOffsetDip = b.TaskbarBarCrossAxisOffsetDip;
            a.TaskbarBarAvoidIcons = b.TaskbarBarAvoidIcons;
            a.TaskbarBarPositionLocked = b.TaskbarBarPositionLocked;
        });
        Capsule("Common.HoverLayer", (a, b) => a with { HoverLayerEnabled = b.HoverLayerEnabled, HoverControls = b.HoverControls });
    }

    private void AddPlayerGroups()
    {
        Add("Settings.Reset.PanelLayout", (a, b) =>
        {
            var source = b.FullPanelPresentation;
            a.FullPanelPresentation = a.FullPanelPresentation with
            {
                Compact = source.Compact, StayOpen = source.StayOpen, SquareSleeve = source.SquareSleeve,
                PanelScale = source.PanelScale, HideArtwork = source.HideArtwork
            };
        });
        Add("Settings.Reset.PanelContent", (a, b) =>
        {
            a.FullPanelPresentation = a.FullPanelPresentation with { LyricsVisible = b.FullPanelPresentation.LyricsVisible };
            a.TaskbarExperience = a.TaskbarExperience with { FullPanel = b.TaskbarExperience.FullPanel };
        });
        Add("Settings.Reset.PanelColor", (a, b) =>
        {
            var source = b.FullPanelPresentation;
            a.FullPanelPresentation = a.FullPanelPresentation with
            {
                VisualTheme = source.VisualTheme, UseFocusPalette = source.UseFocusPalette,
                CardLyricColor = source.CardLyricColor,
                SolidBackgroundColor = source.SolidBackgroundColor, SolidFollowArtwork = source.SolidFollowArtwork
            };
        });
        Add("Settings.Reset.FocusLanguage", (a, b) =>
            a.FullPanelPresentation = a.FullPanelPresentation with { FocusBilingualEnabled = b.FullPanelPresentation.FocusBilingualEnabled });
        Add("Settings.Reset.PanelMotion", (a, b) =>
        {
            var source = b.FullPanelPresentation;
            a.FullPanelPresentation = a.FullPanelPresentation with
            {
                CoverRevolutionSeconds = source.CoverRevolutionSeconds, MotionIntensityPercent = source.MotionIntensityPercent,
                MelodyStyle = source.MelodyStyle, InterludeStyle = source.InterludeStyle, DotsInLyricLine = source.DotsInLyricLine,
                CausticsMaterial = source.CausticsMaterial, AuroraMaterial = source.AuroraMaterial
            };
        });
    }

    private void AddDesktopGroups()
    {
        Add("DesktopCard.Material.Title", (a, b) => a.DesktopCard = a.DesktopCard with
        {
            FollowPanelMotion = b.DesktopCard.FollowPanelMotion, Material = b.DesktopCard.Material, SolidColor = b.DesktopCard.SolidColor, DarkTextOnClear = b.DesktopCard.DarkTextOnClear
        });
        Add("Settings.Reset.DesktopContent", (a, b) => a.DesktopCard = a.DesktopCard with
        {
            Style = b.DesktopCard.Style, HideArtwork = b.DesktopCard.HideArtwork, LyricsVisible = b.DesktopCard.LyricsVisible
        });
        Add("Settings.Reset.Pin", (a, b) => a.DesktopCard = a.DesktopCard with { Topmost = b.DesktopCard.Topmost });
        Add("Settings.Desktop.Secondary", (a, b) => a.DesktopCard = a.DesktopCard with
        {
            AutoShowOnSecondaryWhenPrimaryFullscreen = b.DesktopCard.AutoShowOnSecondaryWhenPrimaryFullscreen,
            AutoShowSecondaryCorner = b.DesktopCard.AutoShowSecondaryCorner
        });
        Add("Settings.Desktop.Restore", (a, b) => a.DesktopCard = a.DesktopCard with
        {
            Left = b.DesktopCard.Left, Top = b.DesktopCard.Top, Size = b.DesktopCard.Size, Scale = b.DesktopCard.Scale
        });
    }
}
