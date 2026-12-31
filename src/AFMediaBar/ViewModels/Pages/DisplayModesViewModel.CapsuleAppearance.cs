using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Utils;

namespace AFMediaBar.ViewModels.Pages;

public partial class DisplayModesViewModel
{
    public CapsuleShape Shape
    {
        get => SettingsManager.Current.TaskbarExperience.Shape;
        set => UpdateExperience(SettingsManager.Current.TaskbarExperience with { Shape = value });
    }

    public double ShapeRadius
    {
        get => SettingsManager.Current.TaskbarExperience.ShapeRadius;
        set => UpdateExperience(SettingsManager.Current.TaskbarExperience with { ShapeRadius = value });
    }

    public bool AutoShapeEdges
    {
        get => SettingsManager.Current.TaskbarExperience.AutoShapeEdges;
        set => UpdateExperience(SettingsManager.Current.TaskbarExperience with { AutoShapeEdges = value });
    }

    public CapsuleInkMode InkMode
    {
        get => SettingsManager.Current.TaskbarExperience.InkMode;
        set => UpdateExperience(SettingsManager.Current.TaskbarExperience with { InkMode = value });
    }

    public bool FollowAlbumInk
    {
        get => SettingsManager.Current.TaskbarExperience.FollowAlbumInk;
        set => UpdateExperience(SettingsManager.Current.TaskbarExperience with { FollowAlbumInk = value });
    }

    public bool HasShapeRadius => Shape is CapsuleShape.Rounded or CapsuleShape.Docked;
    public bool DockedShape => Shape == CapsuleShape.Docked;
    public bool CustomInk => InkMode == CapsuleInkMode.Custom;
    public bool AutomaticInk => SettingsManager.Current.TaskbarExperience.ResolveInkMode(
        SettingsManager.Current.Appearance.PlayerForegroundMode) == PlayerForegroundMode.Automatic;

    public string InkHex
    {
        get => SettingsManager.Current.TaskbarExperience.InkHex;
        set
        {
            if (ColorHex.TryParse(value, out var color))
                UpdateExperience(SettingsManager.Current.TaskbarExperience with { InkHex = ColorHex.Format(color) });
            OnPropertyChanged();
        }
    }

    public bool FillCornerHeight
    {
        get => SettingsManager.Current.TaskbarExperience.FillCornerHeight;
        set => UpdateExperience(SettingsManager.Current.TaskbarExperience with { FillCornerHeight = value });
    }

    public bool ShowCornerBackground
    {
        get => SettingsManager.Current.TaskbarExperience.ShowCornerBackground;
        set => UpdateExperience(SettingsManager.Current.TaskbarExperience with { ShowCornerBackground = value });
    }

    public bool CornerHidesBackground => TaskbarCornerActive && !ShowCornerBackground;

    public bool CanSpinCapsuleArtwork => CanHideCapsuleArtwork && !RoundedCapsuleArtwork;

    public bool RoundedCapsuleArtwork
    {
        get => SettingsManager.Current.TaskbarExperience.RoundedCapsuleArtwork;
        set => UpdateExperience(SettingsManager.Current.TaskbarExperience with { RoundedCapsuleArtwork = value });
    }

    public double CapsuleHeightPercent
    {
        get => SettingsManager.Current.LayoutThicknessScalePercent;
        set
        {
            if (_isRefreshing || !IsTaskbarMode || !double.IsFinite(value) || value == CapsuleHeightPercent) return;
            EditCapsule(() =>
            {
                var settings = SettingsManager.Current;
                settings.LayoutThicknessScalePercent = Math.Clamp(value, 70, 125);
                SettingsManager.RaiseLayoutSettingsChanged(settings.WindowMode, settings.LayoutOrientationMode);
            });
            OnPropertyChanged();
        }
    }

    public int CapsuleFontPercent
    {
        get => SettingsManager.Current.TaskbarExperience.MediaFontSizePercent;
        set => UpdateExperience(SettingsManager.Current.TaskbarExperience with { MediaFontSizePercent = value });
    }

    public bool CenterCapsule
    {
        get => !TaskbarCornerEnabled && SettingsManager.Current.MonitorDocks.Count == 0 &&
            SettingsManager.Current.TaskbarDock == (TaskbarBarPosition.Center, 0, null);
        set
        {
            if (value != CenterCapsule)
                TaskbarPosition = value ? TaskbarBarPosition.Center : TaskbarBarPosition.Auto;
        }
    }

    public bool ScrollLongTitles
    {
        get => SettingsManager.Current.TaskbarExperience.ScrollLongTitles;
        set => UpdateExperience(SettingsManager.Current.TaskbarExperience with { ScrollLongTitles = value });
    }

    private void RaiseCapsuleAppearance()
    {
        OnPropertyChanged(nameof(Shape));
        OnPropertyChanged(nameof(ShapeRadius));
        OnPropertyChanged(nameof(AutoShapeEdges));
        OnPropertyChanged(nameof(InkMode));
        OnPropertyChanged(nameof(FollowAlbumInk));
        OnPropertyChanged(nameof(HasShapeRadius));
        OnPropertyChanged(nameof(DockedShape));
        OnPropertyChanged(nameof(CustomInk));
        OnPropertyChanged(nameof(AutomaticInk));
        OnPropertyChanged(nameof(InkHex));
        OnPropertyChanged(nameof(FillCornerHeight));
        OnPropertyChanged(nameof(CapsuleHeightPercent));
        OnPropertyChanged(nameof(CapsuleFontPercent));
        OnPropertyChanged(nameof(CenterCapsule));
        OnPropertyChanged(nameof(ScrollLongTitles));
        OnPropertyChanged(nameof(RoundedCapsuleArtwork));
        OnPropertyChanged(nameof(ShowCornerBackground));
        OnPropertyChanged(nameof(CornerHidesBackground));
        OnPropertyChanged(nameof(CanSpinCapsuleArtwork));
    }
}
