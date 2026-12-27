using System.Windows.Controls;
using System.Windows.Media;
using AFMediaBar.Classes.Services.Layout;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Utils;
using Pixel = System.Drawing.Point;

namespace AFMediaBar.Views.Windows;

internal sealed partial class GameCapsuleWindow
{
    private TextBlock? _standby;
    private DesktopCapsulePosition? _desktopAnchor;
    private bool PositionLocked => !Automatic && SettingsManager.Current.TaskbarExperience.FloatingCapsuleLocked;
    private int DesktopWidth => (int)Math.Ceiling(ActualWidth * _dpi);
    private int DesktopHeight => (int)Math.Ceiling(ActualHeight * _dpi);

    internal bool IsReturning => _returning;

    internal void RestoreDesktop()
    {
        if (_closed || Automatic) return;
        _landed = true;
        RestoreAnchor(SettingsManager.Current.TaskbarExperience.FloatingCapsulePosition);
        SyncFocus();
    }

    internal void DockIfResting()
    {
        if (_landed && !_inFlight && !_landing && !_returning && _dragGrip == null) ReturnToDock();
    }

    private void ForgetDesktopSession()
    {
        if (!_landed || Automatic) return;
        var current = SettingsManager.Current.TaskbarExperience;
        if (current.FloatingCapsuleEnabled)
            SettingsManager.SetTaskbarExperienceSettings(current with { FloatingCapsuleEnabled = false });
    }

    private void RestoreAnchor(DesktopCapsulePosition? saved)
    {
        _desktopAnchor = saved;
        var target = GameCapsuleGesture.RestoreDesktop(saved, DesktopBounds, DesktopWidth, DesktopHeight, _dpi);
        if (_goal != target || _position != target) Place(target, DesktopBounds);
    }

    private void SaveDesktop(Pixel position, int? width = null)
    {
        if (!_landed || Automatic || _closed || _inFlight || _returning || string.IsNullOrEmpty(_current.deviceId)) return;
        var current = SettingsManager.Current.TaskbarExperience;
        var previous = current.FloatingCapsulePosition;
        var anchor = GameCapsuleGesture.Remember(position, DesktopBounds, DesktopWidth, DesktopHeight, _dpi,
            previous is { } last ? new(last.X, last.Y) : null);
        _desktopAnchor = new DesktopCapsulePosition(_current.deviceId, anchor.X, anchor.Y);
        var next = current with
        {
            FloatingCapsulePosition = _desktopAnchor,
            FloatingCapsuleEnabled = true,
            FloatingCapsuleWidth = width ?? current.FloatingCapsuleWidth
        };
        if (current != next) SettingsManager.SetTaskbarExperienceSettings(next);
    }

    private void SelectCorner(double x, double y)
    {
        if (PositionLocked || _closed || !_landed || _returning || _inFlight) return;
        StopMotion();
        RestoreAnchor(new DesktopCapsulePosition(_current.deviceId, x, y));
        SaveDesktop(_goal);
    }

    private void ShowStandby(bool standby)
    {
        if (Automatic) return;
        if (standby && _standby == null)
        {
            _standby = new TextBlock
            {
                FontSize = 13, FontWeight = FontWeights.Medium, IsHitTestVisible = false,
                Foreground = _back.Background == Dark ? Brushes.White : Brushes.Black,
                TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(12, 0, 12, 0)
            };
            _standby.SetResourceReference(TextBlock.TextProperty, "Loc.FloatingCapsule.Standby");
            _face.Children.Insert(1, _standby);
        }
        if (_standby == null) return;
        _standby.Visibility = standby ? Visibility.Visible : Visibility.Collapsed;
        _bar.Visibility = standby ? Visibility.Hidden : Visibility.Visible;
    }
}
