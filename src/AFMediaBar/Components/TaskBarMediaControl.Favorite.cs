using System.Windows;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Views.Windows;

namespace AFMediaBar.Components;

public partial class TaskBarMediaControl
{
    private QQMusicFavoriteState _favoriteState = QQMusicFavoriteState.Disabled;

    internal QQMusicFavoriteState DisplayedFavoriteState => _favoriteState;
    internal event EventHandler<QQMusicFavoriteState>? FavoriteRequested;

    internal void ApplyFavoriteState(QQMusicFavoriteState state)
    {
        var visibilityChanged = _favoriteState.IsVisible != state.IsVisible;
        _favoriteState = state;
        if (!SettingsManager.Current.TaskbarExperience.FavoriteVisible || !_isConnected)
            return;

        RefreshFavoritePresentation();
        if (visibilityChanged && !_isVertical && _currentMode == WindowMode.Taskbar)
        {
            ApplyTaskbarSectionGeometry(ResolveCurrentPrimaryLength());
            RaiseDesiredSizeChanged(isForcedRefresh: true);
        }
    }

    private void RefreshFavoritePresentation()
    {
        var state = _favoriteState;
        TaskbarFavoriteButton.IsEnabled = _isConnected && state.IsVisible &&
            PlaybackFavoritePresentation.CanInvoke(state, _snapshot.SourceId);
        if (!_isConnected || !state.IsVisible)
            return;

        // 图标跟随胶囊前景，只有播放器回读确认才填实。 / Use the adaptive ink and fill only confirmed likes.
        if (state.Liked == true)
            TaskbarFavoriteIcon.SetResourceReference(HiFiTransportIcon.FillProperty, "TaskbarHoverForegroundBrush");
        else
            TaskbarFavoriteIcon.ClearValue(HiFiTransportIcon.FillProperty);
        PlaybackFavoritePresentation.ApplyDescription(TaskbarFavoriteButton,
            PlaybackFavoritePresentation.Tooltip(state, _snapshot.SourceId));
    }

    private void TaskbarFavoriteButton_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (_isConnected && (TaskbarFavoriteHoverSurface.IsHitTestVisible || Window.GetWindow(this) is GameCapsuleWindow) && TaskbarFavoriteButton.IsEnabled &&
            SettingsManager.Current.TaskbarExperience.FavoriteVisible && SettingsManager.Current.QQMusicFavorite.Enabled &&
            !ShouldSuppressSurfaceClick())
            FavoriteRequested?.Invoke(this, _favoriteState);
    }
}
