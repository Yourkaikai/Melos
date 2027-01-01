using System.ComponentModel;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Utils;
using Region = AFMediaBar.Classes.Services.PlayerClickBindingPolicy.CapsuleRegion;

namespace AFMediaBar.Components;

public partial class TaskBarMediaControl
{
    // BUG-1466. Hit the original WPF tree in its own DPI space. The passive
    // menu surface never receives input and never supplies a command or target.
    internal DependencyObject? MenuHit(int screenX, int screenY)
    {
        if (!Dispatcher.CheckAccess() || !IsLoaded || !IsVisible || PresentationSource.FromVisual(this) == null)
            return null;
        try { return MenuHitAt(PointFromScreen(new Point(screenX, screenY))); }
        catch (InvalidOperationException) { return null; } // Host detached during the shell transition.
        catch (Win32Exception) { return null; }
    }

    internal DependencyObject? MenuHitAt(Point point)
    {
        if (!CanUseMenuControls || !(point.X >= 0 && point.X < ActualWidth && point.Y >= 0 && point.Y < ActualHeight) ||
            GetTaskbarHitVisual(point) is not { } hit) return null;

        // A button owns its glyph. Unrecognised buttons, seek rails and the
        // spaces inside transport groups must never become whole-capsule clicks.
        for (DependencyObject? node = hit; node != null && node != this; node = WindowHelper.GetInputParent(node))
        {
            if (node is ButtonBase button) return MenuAction(button) == null ? null : button;
        }
        var target = SurfaceOf(hit);
        if (target == MainBorder && InCornerTarget(point)) target = InteractionSurface;
        return target != null && MenuAction(target) != null ? target : null;
    }

    // The host already verified a single short press/release on this same
    // target. Recheck the live layer and permission before consuming suppression.
    internal bool InvokeMenuHit(DependencyObject target)
    {
        if (!CanUseMenuControls || MenuAction(target) is not { } action || ShouldSuppressSurfaceClick())
            return false;
        action();
        return true;
    }

    private bool CanUseMenuControls => Dispatcher.CheckAccess() && _currentMode == WindowMode.Taskbar &&
        !IsAutomaticOverlay && !_compactGame && !IsBackgroundPruned && !IsHoldingTrackGap &&
        !IsUpdateOverlayActive && !IsVolumeWaterActive && !_isProgressScrubbing && Mouse.Captured == null &&
        IsVisible && IsEnabled && IsHitTestVisible && Opacity > 0;

    private Action? MenuAction(DependencyObject target)
    {
        if (target is not FrameworkElement { IsVisible: true, IsEnabled: true, IsHitTestVisible: true,
            ActualWidth: > 0, ActualHeight: > 0 } element || target is ButtonBase { IsPressed: true } ||
            !IsAncestorOf(element)) return null;
        for (DependencyObject? node = element; node != null && node != this; node = WindowHelper.GetInputParent(node))
            if (node is UIElement { Opacity: <= 0 }) return null;

        var settings = SettingsManager.Current;
        bool panel = settings.TaskbarExperience.FullLayerEnabled;
        if (target == TaskbarDeviceButton || target == TaskbarOutputDeviceSurface)
            return () => { _outputDeviceSurface = element; OutputDeviceMenuRequested?.Invoke(this, EventArgs.Empty); };
        if (target == TaskbarVolumeButton || target == TaskbarVolumeSurface)
            return () => { _volumeSurface = element; VolumeMenuRequested?.Invoke(this, EventArgs.Empty); };
        if (target == TaskbarFullPanelHandle || target == TaskbarDirectFullPanelHandle)
            return panel ? RequestOpenFullPanel : null;
        if (target == SongImageBorder && !_isConnected) return RequestOpenFullPanel;
        if (target == InteractionSurface && HasCornerTarget && IsTaskbarCorner && panel) return ActivateCorner;
        if (!_isConnected || !_snapshot.IsConnected) return null;

        if (target == TaskbarRestPlayPauseButton || target == TaskbarPlayPauseButton)
            return _canPlayPause ? () => ExecutePlayerClickAction(PlayerClickAction.TogglePlayPause) : null;
        if (target == TaskbarRestPreviousButton || target == TaskbarPreviousButton)
            return _canSkipPrevious ? () => SkipPreviousRequested?.Invoke(this, EventArgs.Empty) : null;
        if (target == TaskbarRestNextButton || target == TaskbarNextButton)
            return _canSkipNext ? () => SkipNextRequested?.Invoke(this, EventArgs.Empty) : null;
        if (target == TaskbarFavoriteButton)
            return TaskbarFavoriteHoverSurface.IsHitTestVisible && settings.TaskbarExperience.FavoriteVisible &&
                settings.QQMusicFavorite.Enabled ? () => FavoriteRequested?.Invoke(this, _favoriteState) : null;

        if (target == SongImageBorder && CoverOpensPlayer)
            return () => CoverPlayerRequested?.Invoke(this, _snapshot.SourceId);
        Region region;
        if (target == SongImageBorder) region = Region.Artwork;
        else if (target == SongInfoSurface || target == SongTitleContainer || target == SongLyricsContainer ||
                 target == SongLyricsSecondaryContainer) region = Region.Text;
        else if (target == TaskbarSpectrumHoverSurface) region = Region.Spectrum;
        else if (target == MainBorder) region = Region.Gap;
        else return null;

        var action = PlayerClickBindingPolicy.ResolveCapsule(settings.Interaction, region, panel);
        return action == PlayerClickAction.Disabled || (action == PlayerClickAction.TogglePlayPause && !_canPlayPause)
            ? null : () => ExecuteCapsuleClick(region);
    }
}
