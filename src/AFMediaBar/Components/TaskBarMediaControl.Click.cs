using System.Windows.Input;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;
using Region = AFMediaBar.Classes.Services.PlayerClickBindingPolicy.CapsuleRegion;

namespace AFMediaBar.Components;

public partial class TaskBarMediaControl
{
    private Point _surfacePressPoint;
    private int _surfacePressTime;
    internal bool HasCornerTarget { get; set; }
    internal bool HasSurfacePress => _pressedSurface is not null;

    private bool CoverOpensPlayer => _currentMode == WindowMode.Taskbar && _isConnected &&
        !IsAutomaticOverlay && !_compactGame && !IsHoldingTrackGap && !IsUpdateOverlayActive && !IsVolumeWaterActive &&
        SettingsManager.Current.Interaction.OpenPlayerOnCoverClick &&
        MediaSourceActivationService.CoverPlayerProcess(_snapshot.SourceId) is not null;

    private void BeginSurfaceClick(object sender, MouseButtonEventArgs e)
    {
        _pressedSurface = SurfaceOf(e.OriginalSource as DependencyObject);
        _surfacePressPoint = e.GetPosition(this);
        _surfacePressTime = e.Timestamp;
    }

    // Match the taskbar's drag threshold in local DIP, including locked bars and covers
    // reserved for the player. Returning to the starting point cannot resurrect a drag.
    internal static bool MovedBeyondClick(Point start, Point now) =>
        Math.Abs(start.X - now.X) >= 4 || Math.Abs(start.Y - now.Y) >= 4;

    private void TrackSurfaceClick(object sender, MouseEventArgs e)
    {
        if (_pressedSurface != null && e.LeftButton == MouseButtonState.Pressed &&
            MovedBeyondClick(_surfacePressPoint, e.GetPosition(this))) _pressedSurface = null;
    }

    // CornerTarget sits behind the capsule so it cannot cover the album, buttons or seek
    // rail. Keep its 12-DIP shortcut where the painted surface itself receives the hit.
    private bool InCornerTarget(Point point) => HasCornerTarget && IsTaskbarCorner &&
        point.X is >= 0 and < 12 && point.Y >= ActualHeight - 12 && point.Y <= ActualHeight;

    internal void ActivateCorner()
    {
        if (IsHoldingTrackGap || !SettingsManager.Current.TaskbarExperience.FullLayerEnabled) return;
        if (_isConnected) ExecuteCapsuleClick(Region.Corner);
        else RequestOpenFullPanel();
    }

    private void ExecuteCapsuleClick(Region region)
    {
        var settings = SettingsManager.Current;
        var action = _currentMode == WindowMode.Taskbar
            ? PlayerClickBindingPolicy.ResolveCapsule(settings.Interaction, region, settings.TaskbarExperience.FullLayerEnabled)
            : PlayerClickBindingPolicy.Resolve(settings.Interaction, region == Region.Artwork, supportsFullPanel: false);
        ExecutePlayerClickAction(action);
    }
}
