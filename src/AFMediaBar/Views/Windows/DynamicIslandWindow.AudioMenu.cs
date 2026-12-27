using System.Diagnostics;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.ViewModels.Windows;

namespace AFMediaBar.Views.Windows;

public partial class DynamicIslandWindow
{
    private readonly AudioControlViewModel _trayAudio;
    private readonly WindowAppearanceService _menuAppearance;
    private readonly NativeMouseInputMonitor _menuMouseInput;
    private TaskbarCompactFlyoutWindow? _trayAudioMenu;
    private IReadOnlyList<AudioDeviceOption> _menuDevices = [];
    private int _menuDeviceIndex;
    private int _menuOutputVersion;
    private ApplicationVolumeItemViewModel? _menuVolume;

    internal event EventHandler? TrayAudioMenuVisibilityChanged;
    internal bool IsTrayAudioMenuVisible => _trayAudioMenu is { IsVisible: true };
    internal bool HasHiddenTrayAudioMenu => _trayAudioMenu is { IsVisible: false };

    internal async Task ToggleTrayAudioMenuAsync(TaskbarCompactFlyoutMode mode, TrayIconBounds? bounds, long press)
    {
        if (_isClosing || !IsVisible) return;
        var flyout = _trayAudioMenu ??= CreateTrayAudioMenu();
        if (flyout.ConsumeDismissalPress(mode, press)) return;
        if (flyout.IsShowing(mode))
        {
            flyout.Dismiss();
            return;
        }

        var anchor = bounds ?? GetTrayMenuFallbackAnchor();
        var source = _lastSnapshot ?? MediaSnapshot.Disconnected;
        _menuDevices = [];
        _menuVolume = null;
        _menuOutputVersion = _trayAudio.CurrentOutput.Version;
        if (mode == TaskbarCompactFlyoutMode.OutputDevice)
            flyout.ShowOutputDevices([], null, anchor, loading: true);
        else
            flyout.ShowVolume(source.SourceName, null, anchor, loading: true);

        var version = flyout.PresentationVersion;
        bool StillOpen() => !_isClosing && flyout.PresentationVersion == version && flyout.IsShowing(mode);
        try
        {
            if (mode == TaskbarCompactFlyoutMode.OutputDevice)
            {
                var requested = _trayAudio.CurrentOutput.Version;
                var devices = await _trayAudio.ReadMenuDevicesAsync();
                if (!StillOpen()) return;
                var output = _trayAudio.CurrentOutput;
                if (requested != output.Version) devices = AudioApplyPolicy.RebaseOutput(devices, output.Id);
                _menuDevices = devices;
                _menuOutputVersion = output.Version;
                _menuDeviceIndex = AudioApplyPolicy.OutputIndex(devices, output.Version, null);
                flyout.ShowOutputDevices(devices, devices.ElementAtOrDefault(_menuDeviceIndex), anchor);
            }
            else
            {
                var volume = await _trayAudio.ReadMenuVolumeAsync(source);
                if (!StillOpen()) return;
                _menuVolume = volume;
                flyout.ShowVolume(source.SourceName, volume?.VolumePercent, anchor);
            }
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"[DynamicIsland] Tray audio read failed: {exception}");
            if (!StillOpen()) return;
            if (mode == TaskbarCompactFlyoutMode.OutputDevice) flyout.ShowDeviceReadFailure();
            else flyout.ShowVolume(source.SourceName, null, anchor);
        }
    }

    private TaskbarCompactFlyoutWindow CreateTrayAudioMenu()
    {
        var flyout = new TaskbarCompactFlyoutWindow(_menuAppearance, _menuMouseInput);
        flyout.IsVisibleChanged += TrayAudioMenu_IsVisibleChanged;
        flyout.OutputDeviceSelected += device => _ = _trayAudio.SelectOutputDeviceAsync(device, defer: false);
        flyout.OutputDeviceWheelRequested += async delta =>
        {
            SyncTrayOutput();
            var index = DeferredCircularSelection.Move(_menuDeviceIndex, delta, _menuDevices.Count);
            if (index < 0) return;
            _menuDeviceIndex = index;
            var version = flyout.PresentationVersion;
            var device = _menuDevices[index];
            flyout.SetOutputDevicePreview(device);
            bool StillOpen() => !_isClosing && flyout.PresentationVersion == version && flyout.IsShowing(TaskbarCompactFlyoutMode.OutputDevice);
            if (await _trayAudio.SelectOutputDeviceAsync(device, defer: true, stillOpen: StillOpen) && StillOpen())
                flyout.Dismiss();
        };
        flyout.VolumeWheelRequested += delta =>
        {
            if (_menuVolume is not { } volume || !flyout.IsShowing(TaskbarCompactFlyoutMode.Volume)) return;
            volume.AdjustVolume(TrayWheelPolicy.GetVolumeSteps(delta) * 2);
            flyout.SetVolumePreview(volume.VolumePercent);
        };
        flyout.VolumeValueRequested += value =>
        {
            if (_menuVolume is { } volume) volume.VolumePercent = value;
        };
        return flyout;
    }

    private async void OnTrayVolumeWriteFailed(ApplicationVolumeItemViewModel row)
    {
        if (_isClosing || _menuVolume != row || _trayAudioMenu?.IsShowing(TaskbarCompactFlyoutMode.Volume) != true) return;
        _trayAudioMenu.ShowVolumeWriteFailure(row.Snapshot.VolumePercent);
        if (_lastSnapshot is not { IsConnected: true } source) return;
        int version = row.EditVersion;
        try
        {
            var fresh = await _trayAudio.ReadMenuVolumeAsync(source);
            if (_isClosing || _menuVolume != row || row.EditVersion != version || _lastSnapshot?.SourceId != source.SourceId ||
                _trayAudioMenu?.IsShowing(TaskbarCompactFlyoutMode.Volume) != true) return;
            _menuVolume = fresh;
            _trayAudioMenu.ShowVolumeWriteFailure(fresh?.VolumePercent);
        }
        catch (Exception ex) { Debug.WriteLine(ex.GetType().Name); }
    }

    private void SyncTrayOutput()
    {
        if (!_isClosing && _trayAudioMenu?.IsShowing(TaskbarCompactFlyoutMode.Volume) == true &&
            _menuOutputVersion != _trayAudio.CurrentOutput.Version)
        {
            _menuVolume = null;
            _trayAudioMenu.Dismiss();
            return;
        }
        if (_isClosing || _trayAudioMenu?.IsShowing(TaskbarCompactFlyoutMode.OutputDevice) != true ||
            _menuDevices.Count == 0) return;
        var output = _trayAudio.CurrentOutput;
        if (_menuOutputVersion == output.Version) return;
        _menuOutputVersion = output.Version;
        _menuDeviceIndex = _menuDevices.ToList().FindIndex(d =>
            string.Equals(d.Id, output.Id, StringComparison.OrdinalIgnoreCase));
        if (_menuDeviceIndex < 0)
        {
            _menuDevices = [];
            _trayAudioMenu.Dismiss();
            return;
        }
        _trayAudioMenu.SetOutputDevicePreview(_menuDevices[_menuDeviceIndex]);
    }

    private void TrayAudioMenu_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        TrayAudioMenuVisibilityChanged?.Invoke(this, EventArgs.Empty);
        if (!_isClosing && !DisplaySuspended && e.NewValue is false && !MediaControl.IsPlaying &&
            !IsCursorWithinWindow() && SettingsManager.Current.DynamicIslandEdgeDocked)
            Collapse(animated: true);
    }

    /// <summary>在灵动岛托盘紧凑菜单隐藏时销毁其分层 HWND 并清空列表引用。 / Disposes the hidden Dynamic Island tray audio menu HWND during idle reclamation.</summary>
    internal bool ReleaseHiddenTrayAudioMenu()
    {
        if (_trayAudioMenu is not { IsVisible: false } flyout)
            return false;

        _trayAudioMenu = null;
        _menuDevices = [];
        _menuVolume = null;
        flyout.IsVisibleChanged -= TrayAudioMenu_IsVisibleChanged;
        flyout.Dispose();
        return true;
    }

    private TrayIconBounds GetTrayMenuFallbackAnchor()
    {
        var point = NativeMethods.GetCursorPos(out var cursor)
            ? new Point(cursor.X, cursor.Y)
            : PointToScreen(new Point(ActualWidth / 2, ActualHeight / 2));
        return new TrayIconBounds((int)point.X, (int)point.Y, (int)point.X + 1, (int)point.Y + 1);
    }
}
