using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Resources;
using System.Diagnostics;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Windows.Media.Devices;

namespace AFMediaBar.Views.Windows;

public partial class TaskbarFullPanelWindow
{
    private readonly PanelSeekConfirmation _seekConfirmation = new();
    private readonly CancellationTokenSource _interactionLifetime = new();
    private readonly PanelAudioCommandQueue _audioCommandQueue = new();
    private readonly PanelAudioCommandQueue _seekCommandQueue = new();
    private int _seekDispatchVersion;
    private int _keyboardSeekVersion;
    private bool _isKeyboardSeeking;
    private double _seekGrabOffset;
    private bool _isWritingProgress;
    private bool _isApplyingAudioUi;
    private bool _isRefreshingAudio;
    private int _audioRefreshVersion;
    private int _feedbackVersion;
    private bool? _pendingMuteTarget;
    private bool _deviceChangePending;
    private int _audioEnvironmentVersion;
    private IReadOnlyList<AudioDeviceOption>? _deferredDevices;
    private DateTimeOffset _lastAudioRefreshAt = DateTimeOffset.MinValue;
    private bool _seekFeedbackActive;
    private long _lastPositionDisplaySeconds = long.MinValue;
    private long _lastHoverTimeSeconds = long.MinValue;
    private double _lastProgressTooltipOffset = double.NaN;
    private long _lastScrubLyricPreviewTicks;
    private Track? _cachedProgressTrack;
    private MouseButtonEventHandler? _progressPointerDownHandler;

    private void InitializePanelInteractions()
    {
        DeviceCombo.DropDownClosed += DeviceCombo_DropDownClosed;
        IsVisibleChanged += PanelInteractions_IsVisibleChanged;
        MediaDevice.DefaultAudioRenderDeviceChanged += OnAudioEnvironmentChanged;
        // Use one captured gesture for presses on both the rail and the thumb.
        ProgressSlider.MouseEnter += ProgressSlider_MouseEnter;
        _progressPointerDownHandler = ProgressSlider_MouseLeftButtonDown;
        ProgressSlider.AddHandler(UIElement.PreviewMouseLeftButtonDownEvent,
            _progressPointerDownHandler, handledEventsToo: true);
    }

    private void ProgressSlider_MouseEnter(object sender, MouseEventArgs e) =>
        _mediaSessionService.PrewarmSeekTarget();

    private void HandleInteractionSnapshotChange(MediaSnapshot next)
    {
        if (!PanelSeekConfirmation.SameTrack(_snapshot, next))
        {
            _seekDispatchVersion++;
            _keyboardSeekVersion++;
            _seekConfirmation.Cancel();
            EndPointerSeek();
            _isKeyboardSeeking = false;
        }
        if (!string.Equals(_snapshot.SourceId, next.SourceId, StringComparison.Ordinal))
        {
            _audioRefreshVersion++;
            _volumeApplyVersion++;
            _pendingMuteTarget = null;
            _currentVolume = null;
            ApplyVolumeToUi();
            HideAudioFeedback();
        }
    }

    private void CancelPanelInteractions()
    {
        if (!_interactionLifetime.IsCancellationRequested)
            _interactionLifetime.Cancel();
        _seekDispatchVersion++;
        _keyboardSeekVersion++;
        _deviceApplyVersion++;
        _volumeApplyVersion++;
        _audioRefreshVersion++;
        _audioEnvironmentVersion++;
        _seekConfirmation.Cancel();
        _pendingMuteTarget = null;
        EndPointerSeek();
        _isKeyboardSeeking = _isVolumeMouseAdjusting = false;
        HideAudioFeedback();
    }

    private void DisposePanelInteractions()
    {
        CancelPanelInteractions();
        MediaDevice.DefaultAudioRenderDeviceChanged -= OnAudioEnvironmentChanged;
        DeviceCombo.DropDownClosed -= DeviceCombo_DropDownClosed;
        IsVisibleChanged -= PanelInteractions_IsVisibleChanged;
        if (ProgressSlider is not null)
        {
            ProgressSlider.MouseEnter -= ProgressSlider_MouseEnter;
            if (_progressPointerDownHandler is not null)
                ProgressSlider.RemoveHandler(UIElement.PreviewMouseLeftButtonDownEvent, _progressPointerDownHandler);
        }
        _progressPointerDownHandler = null;
        _cachedProgressTrack = null;
        // An already-entered COM call cannot be cancelled. It retains the semaphore until it really returns;
        // disposing that semaphore on close would make its eventual finally block throw.
        _interactionLifetime.Dispose();
    }

    private Track? ResolveProgressTrack()
    {
        if (_cachedProgressTrack is { IsLoaded: true } cached && ReferenceEquals(cached.TemplatedParent, ProgressSlider))
            return cached;

        _cachedProgressTrack = ProgressSlider.Template?.FindName("PART_Track", ProgressSlider) as Track;
        return _cachedProgressTrack;
    }

    private void ProgressSlider_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_snapshot.CanSeek || _isClosing ||
            ResolveProgressTrack() is not Track track ||
            PointerTime(track, e.GetPosition(track).X) is not double position)
            return;

        // A grab near the edge of the thumb should keep its original offset.
        var offset = track.Thumb.IsMouseOver ? position - ProgressSlider.Value : 0;
        if (!ProgressSlider.CaptureMouse()) return;
        ProgressSlider.Focus();
        e.Handled = true;
        _seekDispatchVersion++;
        _keyboardSeekVersion++;
        _seekConfirmation.Cancel();
        _isKeyboardSeeking = false;
        _seekGrabOffset = offset;
        _isSeeking = true;
        _mediaSessionService.PrewarmSeekTarget();
        if (_seekFeedbackActive) HideAudioFeedback();
        UpdatePointerTime(e.GetPosition(ProgressSlider));
    }

    private static double? PointerTime(Track track, double x)
    {
        var thumbWidth = track.Thumb.ActualWidth;
        var travel = track.ActualWidth - thumbWidth;
        if (travel <= 0 || !double.IsFinite(x)) return null;
        var fraction = (x - thumbWidth / 2) / travel;
        if (track.IsDirectionReversed) fraction = 1 - fraction;
        return track.Minimum + fraction * (track.Maximum - track.Minimum);
    }

    private void ProgressSlider_MouseMove(object sender, MouseEventArgs e) => UpdatePointerTime(e.GetPosition(ProgressSlider));

    private void UpdatePointerTime(Point pointer)
    {
        if (!_snapshot.CanSeek || ResolveProgressTrack() is not Track track ||
            PointerTime(track, ProgressSlider.TranslatePoint(pointer, track).X) is not double position) return;

        var target = Math.Clamp(position - _seekGrabOffset, ProgressSlider.Minimum, ProgressSlider.Maximum);
        if (_isSeeking)
        {
            ProgressSlider.Value = target;
            long nowTicks = Stopwatch.GetTimestamp();
            if (_lastScrubLyricPreviewTicks == 0 ||
                Stopwatch.GetElapsedTime(_lastScrubLyricPreviewTicks, nowTicks).TotalMilliseconds >= 55.0)
            {
                _lastScrubLyricPreviewTicks = nowTicks;
                UpdateLyrics();
            }
        }
        long hoverSeconds = (long)Math.Max(0, Math.Floor(target));
        if (hoverSeconds != _lastHoverTimeSeconds)
        {
            _lastHoverTimeSeconds = hoverSeconds;
            ProgressHoverTime.Text = FormatTime(hoverSeconds);
        }
        if (ProgressSlider.ToolTip is ToolTip tooltip)
        {
            if (!ReferenceEquals(tooltip.PlacementTarget, ProgressSlider))
                tooltip.PlacementTarget = ProgressSlider;
            double width = tooltip.ActualWidth > 0 ? tooltip.ActualWidth : 48;
            double nextOffset = Math.Clamp(pointer.X - width / 2,
                0, Math.Max(0, ProgressSlider.ActualWidth - width));
            if (double.IsNaN(_lastProgressTooltipOffset) || Math.Abs(nextOffset - _lastProgressTooltipOffset) >= 1.5)
            {
                _lastProgressTooltipOffset = nextOffset;
                tooltip.HorizontalOffset = nextOffset;
            }
        }
    }

    private void EndPointerSeek()
    {
        _isSeeking = false;
        _seekGrabOffset = 0;
        _lastScrubLyricPreviewTicks = 0;
        if (ProgressSlider.IsMouseCaptured) ProgressSlider.ReleaseMouseCapture();
    }

    private async void ProgressSlider_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isSeeking) return;
        // Capture delivers release even outside the thin rail. Sample it once more
        // because WPF can coalesce the last move before the button-up event.
        UpdatePointerTime(e.GetPosition(ProgressSlider));
        var target = ProgressSlider.Value;
        e.Handled = true;
        EndPointerSeek();
        await CommitSeekAsync(target);
    }

    private void ProgressSlider_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (!_isSeeking) return;
        EndPointerSeek();
        UpdateProgress();
    }

    private void ProgressSlider_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_snapshot.CanSeek || _isClosing || e.Key is not (Key.Left or Key.Right or Key.Up or Key.Down or
            Key.PageUp or Key.PageDown or Key.Home or Key.End))
            return;
        BeginKeyboardSeekWindow();
    }

    private void BeginKeyboardSeekWindow()
    {
        // A repeat at the slider limit has no ValueChanged event. Keep the last
        // actual move pending so holding an arrow to either end still seeks there.
        if (_isKeyboardSeeking)
            return;
        _isKeyboardSeeking = true;
        var version = ++_keyboardSeekVersion;
        _ = EndKeyboardSeekWindowAsync(version);
    }

    private async Task EndKeyboardSeekWindowAsync(int version)
    {
        try
        {
            await Task.Delay(400, _interactionLifetime.Token);
            if (!_isClosing && version == _keyboardSeekVersion)
            {
                _isKeyboardSeeking = false;
                UpdateProgress();
            }
        }
        catch (OperationCanceledException) { }
    }

    private void ProgressSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isWritingProgress || PositionText is null)
            return;
        if (_isSeeking || _isKeyboardSeeking)
            DisplayPositionText(e.NewValue);
        if (!_isSeeking && _isKeyboardSeeking && _snapshot.CanSeek)
        {
            _seekDispatchVersion++;
            var version = ++_keyboardSeekVersion;
            _ = SeekFromKeyboardAsync(e.NewValue, version);
        }
    }

    private async Task SeekFromKeyboardAsync(double position, int version)
    {
        var track = _snapshot;
        try
        {
            await Task.Delay(250, _interactionLifetime.Token);
            if (_isClosing || version != _keyboardSeekVersion || !PanelSeekConfirmation.SameTrack(track, _snapshot))
                return;
            _isKeyboardSeeking = false;
            await CommitSeekAsync(position);
        }
        catch (OperationCanceledException) { }
    }

    private async Task CommitSeekAsync(double position)
    {
        if (_isClosing || !_snapshot.CanSeek || _snapshot.Duration <= 0)
            return;
        var dispatch = ++_seekDispatchVersion;
        var track = _snapshot;
        // Selection can advance on the service thread before its queued UI snapshot arrives. Never send an
        // old card's delayed seek into that newer selection.
        if (_mediaSessionService.CurrentSnapshot is not { } current || !PanelSeekConfirmation.SameTrack(track, current))
        {
            _seekConfirmation.Cancel();
            UpdateProgress();
            return;
        }
        var request = _seekConfirmation.Begin(track, position, DateTimeOffset.UtcNow);
        if (request == 0)
            return;
        UpdateProgress();
        UpdateLyrics();
        try
        {
            // Most players report the new clock asynchronously. QQ can also return the
            // sample it verified at the destination before the next regular timeline event.
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_interactionLifetime.Token);
            timeout.CancelAfter(PanelSeekConfirmation.ConfirmationTimeout);
            var token = timeout.Token;
            bool CurrentRequest() => !token.IsCancellationRequested && !_isClosing && dispatch == _seekDispatchVersion;
            var result = SeekDispatchResult.PendingAsync;
            var executed = await _seekCommandQueue.RunAsync(
                async () =>
                {
                    result = await _mediaSessionService.SeekWithReadbackAsync(Math.Clamp(position, 0, track.Duration), CurrentRequest);
                    return true;
                },
                () => CurrentRequest() &&
                _mediaSessionService.CurrentSnapshot is { } selected && PanelSeekConfirmation.SameTrack(track, selected),
                token).WaitAsync(token);
            if (!executed || _isClosing || dispatch != _seekDispatchVersion)
                return;
            if (result == SeekDispatchResult.Verified &&
                _mediaSessionService.CurrentSnapshot is { } confirmed && PanelSeekConfirmation.SameTrack(track, confirmed))
            {
                _seekConfirmation.Cancel();
                if (_seekFeedbackActive) HideAudioFeedback();
                if (ReferenceEquals(_snapshot, confirmed) || Equals(_snapshot, confirmed))
                {
                    UpdateProgress();
                    UpdateLyrics();
                }
                else
                {
                    ApplySnapshot(confirmed);
                }
            }
            else if (result == SeekDispatchResult.Failed && _seekConfirmation.Fail(request))
            {
                ShowAudioFeedback("Panel.Feedback.SeekUnconfirmed", error: true);
                UpdateProgress();
                UpdateLyrics();
            }
        }
        catch (OperationCanceledException)
        {
            if (!_isClosing && dispatch == _seekDispatchVersion && _seekConfirmation.Fail(request))
            {
                ShowAudioFeedback("Panel.Feedback.SeekUnconfirmed", error: true);
                UpdateProgress();
                UpdateLyrics();
            }
        }
        catch (Exception exception)
        {
            if (!_isClosing && dispatch == _seekDispatchVersion && _seekConfirmation.Fail(request))
            {
                ShowAudioFeedback("Panel.Feedback.SeekFailed", error: true);
                UpdateProgress();
                UpdateLyrics();
            }
            Debug.WriteLine($"[TaskbarFullPanelWindow] Seek request failed: {exception}");
        }
    }

    private async Task RefreshAudioCoreAsync(bool force = false)
    {
        if (!Dispatcher.CheckAccess())
        {
            if (!Dispatcher.HasShutdownStarted && !_isClosing)
                await Dispatcher.InvokeAsync(() => RefreshAudioCoreAsync(force)).Task.Unwrap();
            return;
        }
        var now = DateTimeOffset.UtcNow;
        if (_isClosing || _isRefreshingAudio || (!force && (_deviceChangePending || now - _lastAudioRefreshAt < TimeSpan.FromSeconds(2))))
            return;
        _lastAudioRefreshAt = now;
        _isRefreshingAudio = true;
        var version = ++_audioRefreshVersion;
        var source = _snapshot.SourceId;
        var hadVolume = _currentVolume is not null;
        var previousDefault = (DeviceCombo.SelectedItem as AudioDeviceOption)?.Id;
        try
        {
            // WinRT's default-device lookup runs synchronously before its first
            // await. Keep that COM work off the opening/rendering thread as well.
            var devices = await Task.Run(_audioInteractionService.GetOutputDevicesAsync)
                .WaitAsync(TimeSpan.FromSeconds(3), _interactionLifetime.Token);
            var volume = await Task.Run(_audioInteractionService.GetCurrentMediaVolume)
                .WaitAsync(TimeSpan.FromSeconds(3), _interactionLifetime.Token);
            if (_isClosing || Dispatcher.HasShutdownStarted || version != _audioRefreshVersion || source != _snapshot.SourceId)
                return;
            if (!Dispatcher.CheckAccess())
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    if (_isClosing || version != _audioRefreshVersion || source != _snapshot.SourceId)
                        return;
                    ApplyAudioRefreshResult(devices, volume, hadVolume, previousDefault);
                });
                return;
            }
            ApplyAudioRefreshResult(devices, volume, hadVolume, previousDefault);
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (Exception exception)
        {
            if (!_isClosing && !Dispatcher.HasShutdownStarted && version == _audioRefreshVersion)
            {
                void ApplyFailure()
                {
                    if (_isClosing || version != _audioRefreshVersion) return;
                    _currentVolume = null;
                    ApplyVolumeToUi();
                    VolumeUnavailableText.ToolTip = Translations.Format("Audio.Status.ReadFailed", exception.Message);
                    ShowAudioFeedback("Panel.Feedback.ReadFailed", error: true);
                }
                if (Dispatcher.CheckAccess()) ApplyFailure();
                else _ = Dispatcher.BeginInvoke((Action)ApplyFailure);
            }
            Debug.WriteLine($"[TaskbarFullPanelWindow] Audio refresh failed: {exception}");
        }
        finally
        {
            _isRefreshingAudio = false;
            if (!_isClosing && !Dispatcher.HasShutdownStarted && source != _snapshot.SourceId &&
                (Dispatcher.CheckAccess() ? IsVisible : false))
                _ = RefreshAudioCoreAsync(force: true);
        }
    }

    private void ApplyAudioRefreshResult(
        IReadOnlyList<AudioDeviceOption> devices,
        ApplicationVolumeSnapshot? volume,
        bool hadVolume,
        string? previousDefault)
    {
        ApplyDeviceOptions(devices);
        _currentVolume = volume;
        ApplyVolumeToUi();
        if (hadVolume && volume is null)
            ShowAudioFeedback("Panel.Feedback.SessionUnavailable", error: true);
        else if (previousDefault is not null && !_deviceChangePending &&
            !PanelAudioConfirmationPolicy.DeviceConfirmed(previousDefault, devices))
            ShowAudioFeedback("Panel.Feedback.DeviceSwitched");
    }

    private void ApplyDeviceOptions(IReadOnlyList<AudioDeviceOption> devices)
    {
        if (DeviceCombo.IsDropDownOpen && DeviceCombo.Items.Count > 0)
        {
            _deferredDevices = devices;
            return;
        }
        _isLoadingDevices = true;
        try
        {
            DeviceCombo.ItemsSource = devices;
            DeviceCombo.SelectedItem = devices.FirstOrDefault(device => device.IsDefault);
        }
        finally { _isLoadingDevices = false; }
    }

    private void DeviceCombo_DropDownClosed(object? sender, EventArgs e)
    {
        if (_deferredDevices is not { } devices || _isClosing)
            return;
        _deferredDevices = null;
        ApplyDeviceOptions(devices);
    }

    private void OnAudioEnvironmentChanged(object? sender, DefaultAudioRenderDeviceChangedEventArgs e)
    {
        if (Dispatcher.HasShutdownStarted || _isClosing)
            return;
        _ = Dispatcher.BeginInvoke(new Action(async () =>
        {
            if (_isClosing)
                return;
            var version = ++_audioEnvironmentVersion;
            try
            {
                await Task.Delay(250, _interactionLifetime.Token);
                if (_isClosing || version != _audioEnvironmentVersion || _deviceChangePending)
                    return;
                await RefreshAudioCoreAsync(force: true);
            }
            catch (OperationCanceledException) { }
        }));
    }

    private async Task ApplyOutputDeviceCoreAsync(AudioDeviceOption device, int version, TimeSpan delay)
    {
        _audioRefreshVersion++;
        _deviceChangePending = true;
        try
        {
            if (delay > TimeSpan.Zero)
                await Task.Delay(delay, _interactionLifetime.Token);
            if (_isClosing || version != _deviceApplyVersion)
                return;
            ShowAudioFeedback("Panel.Feedback.DeviceSwitching");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_interactionLifetime.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(4));
            await RunSerializedAudioWriteAsync(async () =>
            {
                await _audioInteractionService.SetOutputDeviceAsync(device);
                return true;
            }, () => version == _deviceApplyVersion, timeout.Token).WaitAsync(timeout.Token);

            IReadOnlyList<AudioDeviceOption> devices = Array.Empty<AudioDeviceOption>();
            for (var attempt = 0; attempt < 4; attempt++)
            {
                devices = await _audioInteractionService.GetOutputDevicesAsync().WaitAsync(timeout.Token);
                if (_isClosing || version != _deviceApplyVersion)
                    return;
                if (PanelAudioConfirmationPolicy.DeviceConfirmed(device.Id, devices))
                    break;
                await Task.Delay(200, timeout.Token);
            }
            if (_isClosing || version != _deviceApplyVersion)
                return;
            ApplyDeviceOptions(devices);
            var confirmed = PanelAudioConfirmationPolicy.DeviceConfirmed(device.Id, devices);
            ShowAudioFeedback(confirmed ? "Panel.Feedback.DeviceSwitched" : "Panel.Feedback.DeviceFailed", error: !confirmed);
            var actualVolume = await Task.Run(_audioInteractionService.GetCurrentMediaVolume).WaitAsync(timeout.Token);
            if (!_isClosing && version == _deviceApplyVersion)
            {
                _currentVolume = actualVolume;
                ApplyVolumeToUi();
            }
        }
        catch (OperationCanceledException)
        {
            if (!_isClosing && version == _deviceApplyVersion)
            {
                ShowAudioFeedback("Panel.Feedback.DeviceFailed", error: true);
                await RefreshAudioCoreAsync(force: true);
            }
        }
        catch (Exception exception)
        {
            if (!_isClosing && version == _deviceApplyVersion)
            {
                ShowAudioFeedback("Panel.Feedback.DeviceFailed", error: true);
                await RefreshAudioCoreAsync(force: true);
            }
            Debug.WriteLine($"[TaskbarFullPanelWindow] Output-device change failed: {exception}");
        }
        finally
        {
            if (version == _deviceApplyVersion)
                _deviceChangePending = false;
        }
    }

    private async Task QueueVolumeCoreAsync(int value, TimeSpan delay)
    {
        if (_isClosing || _currentVolume is not { } volume)
            return;
        _audioRefreshVersion++;
        var version = ++_volumeApplyVersion;
        var source = _snapshot.SourceId;
        _pendingMuteTarget = null;
        try
        {
            if (delay > TimeSpan.Zero)
                await Task.Delay(delay, _interactionLifetime.Token);
            if (!IsCurrentVolumeWrite(version, source))
                return;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_interactionLifetime.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            var applied = await RunSerializedAudioWriteAsync(() => Task.Run(() =>
                _audioInteractionService.SetApplicationVolume(volume.ProcessName, value)),
                () => IsCurrentVolumeWrite(version, source), timeout.Token).WaitAsync(timeout.Token);
            var actual = await Task.Run(_audioInteractionService.GetCurrentMediaVolume).WaitAsync(timeout.Token);
            if (!IsCurrentVolumeWrite(version, source))
                return;
            _currentVolume = PanelAudioConfirmationPolicy.SameProcess(volume.ProcessName, actual) ? actual : null;
            ApplyVolumeToUi();
            var confirmed = PanelAudioConfirmationPolicy.VolumeConfirmed(applied, volume.ProcessName, value, actual);
            ShowAudioFeedback(confirmed ? "Panel.Feedback.VolumeSet" : "Panel.Feedback.VolumeFailed", !confirmed,
                actual?.VolumePercent ?? value);
        }
        catch (OperationCanceledException)
        {
            if (IsCurrentVolumeWrite(version, source))
            {
                ApplyVolumeToUi();
                ShowAudioFeedback("Panel.Feedback.VolumeFailed", error: true);
            }
        }
        catch (Exception exception)
        {
            if (IsCurrentVolumeWrite(version, source))
            {
                ApplyVolumeToUi();
                ShowAudioFeedback("Panel.Feedback.VolumeFailed", error: true);
            }
            Debug.WriteLine($"[TaskbarFullPanelWindow] Application-volume change failed: {exception}");
        }
    }

    private bool IsCurrentVolumeWrite(int version, string source) =>
        !_isClosing && version == _volumeApplyVersion && source == _snapshot.SourceId;

    private async Task ToggleMuteAsync()
    {
        if (_isClosing || _currentVolume is not { } volume)
            return;
        _audioRefreshVersion++;
        var target = !(_pendingMuteTarget ?? volume.IsMuted);
        _pendingMuteTarget = target;
        var version = ++_volumeApplyVersion;
        var source = _snapshot.SourceId;
        ShowAudioFeedback("Panel.Feedback.AudioUpdating");
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_interactionLifetime.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            var applied = await RunSerializedAudioWriteAsync(() => Task.Run(() =>
                _audioInteractionService.SetApplicationMute(volume.ProcessName, target)),
                () => IsCurrentVolumeWrite(version, source), timeout.Token).WaitAsync(timeout.Token);
            var actual = await Task.Run(_audioInteractionService.GetCurrentMediaVolume).WaitAsync(timeout.Token);
            if (!IsCurrentVolumeWrite(version, source))
                return;
            _currentVolume = PanelAudioConfirmationPolicy.SameProcess(volume.ProcessName, actual) ? actual : null;
            ApplyVolumeToUi();
            var confirmed = PanelAudioConfirmationPolicy.MuteConfirmed(applied, volume.ProcessName, target, actual);
            ShowAudioFeedback(confirmed ? (target ? "Panel.Feedback.Muted" : "Panel.Feedback.Unmuted") : "Panel.Feedback.MuteFailed",
                error: !confirmed);
        }
        catch (OperationCanceledException)
        {
            if (IsCurrentVolumeWrite(version, source))
                ShowAudioFeedback("Panel.Feedback.MuteFailed", error: true);
        }
        catch (Exception exception)
        {
            if (IsCurrentVolumeWrite(version, source))
                ShowAudioFeedback("Panel.Feedback.MuteFailed", error: true);
            Debug.WriteLine($"[TaskbarFullPanelWindow] Application-mute toggle failed: {exception}");
        }
        finally
        {
            if (version == _volumeApplyVersion)
                _pendingMuteTarget = null;
        }
    }

    private Task<bool> RunSerializedAudioWriteAsync(Func<Task<bool>> action, Func<bool> isCurrent, CancellationToken token) =>
        _audioCommandQueue.RunAsync(action, () => !_isClosing && isCurrent(), token);

    private void ShowAudioFeedback(string key, bool error = false, params object[] values)
    {
        if (_isClosing || Dispatcher.HasShutdownStarted)
            return;
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.BeginInvoke(() => ShowAudioFeedback(key, error, values));
            return;
        }
        var text = Translations.Format(key, values);
        var feedback = FindName("AudioFeedbackText") as TextBlock;
        var version = ++_feedbackVersion;
        if (feedback is not null)
        {
            feedback.Text = text;
            feedback.SetResourceReference(TextBlock.ForegroundProperty, error ? "HiFiDockInkStrongBrush" : "HiFiDockInkBrush");
            feedback.BeginAnimation(OpacityProperty, null);
            feedback.Opacity = 1;
            feedback.Visibility = Visibility.Visible;
        }
        // Keep ProgressSlider.ToolTip intact as its XAML <ToolTip> instance: replacing a ToolTip control
        // with a string and later restoring it throws WPF's "ToolTip cannot have a logical or visual parent"
        // and duplicates the inline AudioFeedbackText banner over the track title.
        _seekFeedbackActive = key.StartsWith("Panel.Feedback.Seek", StringComparison.Ordinal);
        _ = ExpireAudioFeedbackAsync(version, error ? 4200 : 2300);
    }

    private async Task ExpireAudioFeedbackAsync(int version, int delay)
    {
        try
        {
            await Task.Delay(delay, _interactionLifetime.Token);
            if (_isClosing || Dispatcher.HasShutdownStarted || version != _feedbackVersion)
                return;
            if (FindName("AudioFeedbackText") is TextBlock feedback && ResolvePanelMotion().UseTransitions)
            {
                feedback.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(180)));
                await Task.Delay(180, _interactionLifetime.Token);
            }
            if (!_isClosing && !Dispatcher.HasShutdownStarted && version == _feedbackVersion)
                HideAudioFeedback();
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
    }

    private void HideAudioFeedback()
    {
        if (Dispatcher.HasShutdownStarted)
            return;
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.BeginInvoke(HideAudioFeedback);
            return;
        }
        _feedbackVersion++;
        if (FindName("AudioFeedbackText") is TextBlock feedback)
        {
            feedback.BeginAnimation(OpacityProperty, null);
            feedback.Opacity = 0;
            feedback.Visibility = Visibility.Collapsed;
        }
        _seekFeedbackActive = false;
    }

    private void AudioFlyout_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && !e.Handled)
            CloseAudioLayer(e);
    }

    private void CloseAudioLayer(KeyEventArgs e)
    {
        if (DeviceCombo.IsDropDownOpen)
        {
            DeviceCombo.IsDropDownOpen = false;
            DeviceCombo.Focus();
        }
        else
        {
            AudioFlyoutPopup.IsOpen = false;
            AudioPopoverButton.Focus();
        }
        e.Handled = true;
    }

    private async Task HandlePanelShortcutAsync(KeyEventArgs e)
    {
        if (_isClosing || e.Handled || PanelMenuIsOpen)
            return;
        if (e.Key == Key.Escape)
        {
            if (AudioFlyoutPopup.IsOpen)
                CloseAudioLayer(e);
            else if (!DeviceCombo.IsDropDownOpen)
            {
                ReleasePanelPin();
                RequestClose();
                e.Handled = true;
            }
            return;
        }

        var nativeInput = DeviceCombo.IsDropDownOpen;
        var buttonOwnsSpace = false;
        for (DependencyObject? current = Keyboard.FocusedElement as DependencyObject; current is not null;)
        {
            nativeInput |= current is TextBoxBase or PasswordBox or Selector or Slider or ScrollBar;
            buttonOwnsSpace |= current is ButtonBase;
            current = current is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }
        var action = PanelKeyboardShortcutPolicy.Resolve(e.Key, Keyboard.Modifiers, nativeInput, buttonOwnsSpace, e.IsRepeat);
        switch (action)
        {
            case PanelKeyboardAction.TogglePlayback when _snapshot.CanPlayPause:
                e.Handled = true;
                await TogglePlaybackOptimisticallyAsync();
                break;
            case PanelKeyboardAction.PreviousTrack when IsCurrentControlSource && _snapshot.CanSkipPrevious:
                e.Handled = true;
                await _mediaSessionService.SkipPreviousAsync();
                break;
            case PanelKeyboardAction.NextTrack when IsCurrentControlSource && _snapshot.CanSkipNext:
                e.Handled = true;
                await _mediaSessionService.SkipNextAsync();
                break;
            case PanelKeyboardAction.SeekBack or PanelKeyboardAction.SeekForward when _snapshot.CanSeek:
                e.Handled = true;
                BeginKeyboardSeekWindow();
                var step = ProgressSlider.SmallChange;
                ProgressSlider.Value = Math.Clamp(ProgressSlider.Value + (action == PanelKeyboardAction.SeekForward ? step : -step),
                    0, ProgressSlider.Maximum);
                break;
            case PanelKeyboardAction.VolumeDown or PanelKeyboardAction.VolumeUp when _currentVolume is not null:
                e.Handled = true;
                var value = Math.Clamp((int)Math.Round(VolumeSlider.Value) + (action == PanelKeyboardAction.VolumeUp ? 2 : -2), 0, 100);
                _isApplyingAudioUi = true;
                try { VolumeSlider.Value = value; VolumeText.Text = $"{value}%"; }
                finally { _isApplyingAudioUi = false; }
                await QueueVolumeCoreAsync(value, VolumeWheelApplyDelay);
                break;
            case PanelKeyboardAction.ToggleMute when _currentVolume is not null:
                e.Handled = true;
                await ToggleMuteAsync();
                break;
        }
    }

    private void PanelInteractions_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e) =>
        ConfigureProgressTimer();

    private void ConfigureProgressTimer()
    {
        if (_timer is null)
            return;
        if (_displaySuspended || _isClosing || !IsVisible)
        {
            _timer.Stop();
            return;
        }
        var activeTimeline = (MediaControlsSection.Visibility == Visibility.Visible ||
            (MediaInfoSection.Visibility == Visibility.Visible && PanelPreferences.LyricsVisible)) &&
            (_snapshot.IsPlaying || _isSeeking || _isKeyboardSeeking || _seekConfirmation.IsPending);
        if (!activeTimeline && !_toggleLatched && _anchorTaskbar is null)
        {
            if (_timer.IsEnabled)
                _timer.Stop();
            return;
        }
        var interval = TimeSpan.FromMilliseconds(activeTimeline ? 50 : (_toggleLatched ? 250 : 500));
        if (_timer.Interval != interval)
            _timer.Interval = interval;
        if (!_timer.IsEnabled)
            _timer.Start();
    }

    private void DisplayPositionText(double position)
    {
        var seconds = (long)Math.Max(0, Math.Floor(position));
        if (seconds == _lastPositionDisplaySeconds)
            return;
        _lastPositionDisplaySeconds = seconds;
        PositionText.Text = FormatTime(seconds);
    }
}
