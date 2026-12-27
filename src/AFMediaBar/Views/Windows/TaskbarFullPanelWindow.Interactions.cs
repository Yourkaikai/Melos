using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services.Audio;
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
    private readonly PanelAudioCommandQueue _outputCommandQueue = new();
    private int _seekDispatchVersion;
    private int _keyboardSeekVersion;
    private bool _isKeyboardSeeking;
    private MediaSeekCoordinator.Request? _pointerSeekIntent;
    private double _seekGrabOffset;
    private bool _isWritingProgress;
    private bool _isApplyingAudioUi;
    private bool _isRefreshingAudio;
    private int _audioRefreshVersion;
    private int _feedbackVersion;
    private bool? _pendingMuteTarget;
    private bool _deviceChangePending;
    private int _audioEnvironmentVersion;
    private int _listedOutputVersion = -1;
    private (int Output, IReadOnlyList<AudioDeviceOption> Devices)? _deferredDevices;
    private string? _volumeOutputDeviceId;
    private DateTimeOffset _lastAudioRefreshAt = DateTimeOffset.MinValue;
    private bool _seekFeedbackActive;
    private long _lastPositionDisplaySeconds = long.MinValue;
    private long _lastHoverTimeSeconds = long.MinValue;
    private FrameworkElement? _cueOwner;
    private long _lastScrubLyricPreviewTicks;
    private Track? _cachedProgressTrack;
    private MouseButtonEventHandler? _progressPointerDownHandler;

    private void InitializePanelInteractions()
    {
        DeviceCombo.DropDownClosed += DeviceCombo_DropDownClosed;
        IsVisibleChanged += PanelInteractions_IsVisibleChanged;
        _audioMonitor.DefaultOutputChanged += OnAudioEnvironmentChanged;
        // Use one captured gesture for presses on both the rail and the thumb.
        ProgressSlider.MouseEnter += ProgressSlider_MouseEnter;
        _progressPointerDownHandler = ProgressSlider_MouseLeftButtonDown;
        ProgressSlider.AddHandler(UIElement.PreviewMouseLeftButtonDownEvent,
            _progressPointerDownHandler, handledEventsToo: true);
    }

    private void ProgressSlider_MouseEnter(object sender, MouseEventArgs e) =>
        _mediaSessionService.PrewarmSeekTarget();

    private void CancelPanelSeeking(bool includeSubmitted = true)
    {
        if (!includeSubmitted && !_isSeeking && !_isKeyboardSeeking)
            return;
        _seekDispatchVersion++;
        _keyboardSeekVersion++;
        if (includeSubmitted)
            _seekConfirmation.Cancel();
        EndPointerSeek();
        _isKeyboardSeeking = false;
    }

    private void HandleInteractionSnapshotChange(MediaSnapshot next)
    {
        if (!PanelSeekConfirmation.SameTrack(_snapshot, next))
        {
            CancelPanelSeeking();
            if (_seekFeedbackActive) HideAudioFeedback();
        }
        if (_snapshot.IsConnected != next.IsConnected ||
            !string.Equals(_snapshot.SourceId, next.SourceId, StringComparison.Ordinal))
        {
            _audioRefreshVersion++;
            _lastAudioRefreshAt = DateTimeOffset.MinValue;
            InvalidatePanelVolume();
            HideAudioFeedback();
        }
    }

    private void InvalidatePanelVolume()
    {
        _volumeApplyVersion++;
        _pendingMuteTarget = null;
        _currentVolume = null;
        ApplyVolumeToUi();
    }

    private void CancelPanelInteractions()
    {
        if (!_interactionLifetime.IsCancellationRequested)
            _interactionLifetime.Cancel();
        CancelPanelSeeking();
        _deviceApplyVersion++;
        _deviceChangePending = false;
        _deferredDevices = null;
        _volumeApplyVersion++;
        _audioRefreshVersion++;
        _audioEnvironmentVersion++;
        _pendingMuteTarget = null;
        _volumeDragStart = null;
        HideAudioFeedback();
    }

    private void DisposePanelInteractions()
    {
        CancelPanelInteractions();
        _audioMonitor.DefaultOutputChanged -= OnAudioEnvironmentChanged;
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
        // Reserve on capture so a disconnect/reconnect inside a single dispatcher turn retires this drag.
        _pointerSeekIntent = _mediaSessionService.BeginSeekRequest();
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

    private void ProgressSlider_MouseMove(object sender, MouseEventArgs e)
    {
        if (_isSeeking && (e.LeftButton != MouseButtonState.Pressed || !ProgressSlider.IsMouseCaptured))
        {
            CancelPanelSeeking();
            UpdateProgress();
            UpdateLyrics();
            return;
        }
        UpdatePointerTime(e.GetPosition(ProgressSlider));
    }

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
        ShowCue(ProgressSlider, target);
    }

    private void SetPlaybackWait(bool waiting)
    {
        // The player's Changing signal owns the wait state. Never simulate playback or a timeout.
        if (_cueOwner is { } owner) HideCue(owner);
        bool animate = ResolvePanelMotion().UseTransitions && !SystemParameters.HighContrast;
        var duration = TimeSpan.FromMilliseconds(waiting ? 190 : 240);
        Components.GlassControlMotion.Animate(PlaybackWaitBars, OpacityProperty, waiting ? 1 : 0, duration, animate);
        Components.GlassControlMotion.Animate(TimeReadoutStrip, OpacityProperty, waiting ? 0 : 1, duration, animate);
    }

    private void ShowCue(FrameworkElement owner, double target)
    {
        if (_snapshot.IsPlaybackChanging || !_snapshot.CanSeek || _snapshot.Duration <= 0 || !double.IsFinite(target)) return;
        SeekCue.Fraction = target / _snapshot.Duration;
        long seconds = (long)Math.Max(0, Math.Floor(target));
        if (seconds != _lastHoverTimeSeconds)
        {
            _lastHoverTimeSeconds = seconds;
            ProgressHoverTime.Text = FormatTime(seconds);
        }
        if (_cueOwner is null) SetCueVisible(true);
        _cueOwner = owner;
    }

    private void HideCue(FrameworkElement owner)
    {
        if (_cueOwner != owner) return;
        _cueOwner = null;
        SetCueVisible(false);
    }

    private void SetCueVisible(bool visible)
    {
        bool animate = ResolvePanelMotion().UseTransitions && !SystemParameters.HighContrast;
        var duration = TimeSpan.FromMilliseconds(visible ? 135 : 185);
        Components.GlassControlMotion.Animate(SeekCue, OpacityProperty, visible ? 1 : 0, duration, animate);
        Components.GlassControlMotion.Animate(TimeReadoutStrip, OpacityProperty, visible ? 0 : 1, duration, animate);
        Components.GlassControlMotion.Animate(ProgressHoverTime, OpacityProperty, visible ? 1 : 0, duration, animate);
    }

    private void ProgressSlider_MouseLeave(object sender, MouseEventArgs e)
    {
        if (!_isSeeking) HideCue(ProgressSlider);
    }

    private void EndPointerSeek()
    {
        _isSeeking = false;
        _pointerSeekIntent = null;
        _seekGrabOffset = 0;
        _lastScrubLyricPreviewTicks = 0;
        if (ProgressSlider.IsMouseCaptured) ProgressSlider.ReleaseMouseCapture();
        if (!ProgressSlider.IsMouseOver) HideCue(ProgressSlider);
    }

    private async void ProgressSlider_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isSeeking) return;
        // Capture delivers release even outside the thin rail. Sample it once more
        // because WPF can coalesce the last move before the button-up event.
        UpdatePointerTime(e.GetPosition(ProgressSlider));
        var target = ProgressSlider.Value;
        var intent = _pointerSeekIntent;
        e.Handled = true;
        EndPointerSeek();
        await CommitSeekAsync(target, pointerIntent: intent);
    }

    private void ProgressSlider_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (!_isSeeking) return;
        EndPointerSeek();
        UpdateProgress();
        // A paused panel may stop its timer as soon as the drag ends.
        UpdateLyrics();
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
            _ = CommitSeekAsync(e.NewValue, fromKeyboard: true);
    }

    private async Task CommitSeekAsync(double position, bool fromKeyboard = false,
        MediaSeekCoordinator.Request? pointerIntent = null, bool allowNetEaseWindow = false, bool dismissNetEasePromotion = false)
    {
        if (_isClosing) return;
        if (pointerIntent?.IsCurrent == false)
        {
            // The queued display update may not have run yet. Leave a newer seek's confirmation intact.
            UpdateProgress();
            UpdateLyrics();
            return;
        }
        if (_seekFeedbackActive) HideAudioFeedback();
        var dispatch = ++_seekDispatchVersion;
        ++_keyboardSeekVersion;
        _isKeyboardSeeking = fromKeyboard;
        var track = _snapshot;

        // The service can advance before the panel receives its queued UI snapshot.
        bool IsSelected() => _snapshot.CanSeek && _snapshot.Duration > 0 &&
            PanelSeekConfirmation.SameTrack(track, _snapshot) &&
            _mediaSessionService.CurrentSnapshot is { CanSeek: true } current &&
            PanelSeekConfirmation.SameTrack(track, current);

        void RestoreProgress()
        {
            _isKeyboardSeeking = false;
            _seekConfirmation.Cancel();
            UpdateProgress();
            UpdateLyrics();
        }

        if (!IsSelected())
        {
            RestoreProgress();
            return;
        }

        // Reserve at input time. A click on another surface during key repeat must win.
        var intent = pointerIntent ?? _mediaSessionService.BeginSeekRequest();
        if (fromKeyboard)
        {
            try { await Task.Delay(250, _interactionLifetime.Token); }
            catch (OperationCanceledException) { return; }
            if (_isClosing || dispatch != _seekDispatchVersion) return;
            if (!intent.IsCurrent || !IsSelected())
            {
                RestoreProgress();
                return;
            }
            _isKeyboardSeeking = false;
            // The confirmation clock starts at dispatch, after the key-repeat delay.
            track = _snapshot;
        }

        var request = _seekConfirmation.Begin(track, Math.Clamp(position, 0, track.Duration), DateTimeOffset.UtcNow, intent);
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
            bool CurrentRequest() => !_isClosing && dispatch == _seekDispatchVersion;
            var result = await _mediaSessionService.SeekWithReadbackAsync(Math.Clamp(position, 0, track.Duration), CurrentRequest, intent, token,
                    allowNetEaseWindow, dismissNetEasePromotion)
                .WaitAsync(token);
            if (!intent.IsCurrent || !CurrentRequest())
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
            else if (result is SeekDispatchResult.NetEaseWindowRequired or SeekDispatchResult.NetEasePromotionBlocked &&
                     _seekConfirmation.Fail(request))
            {
                HideAudioFeedback();
                NetEaseSeekAction.Offer(track, intent, position, result);
                _seekFeedbackActive = true;
                _ = ExpireAudioFeedbackAsync(_feedbackVersion, Components.NetEaseSeekButton.OfferMilliseconds);
                UpdateProgress();
                UpdateLyrics();
            }
            else if (result == SeekDispatchResult.Failed && _seekConfirmation.Fail(request))
            {
                ShowAudioFeedback(PanelSeekConfirmation.UnconfirmedFeedback(_snapshot), error: true);
                UpdateProgress();
                UpdateLyrics();
            }
        }
        catch (OperationCanceledException)
        {
            if (intent.IsCurrent && !_isClosing && dispatch == _seekDispatchVersion && _seekConfirmation.Fail(request))
            {
                ShowAudioFeedback(PanelSeekConfirmation.UnconfirmedFeedback(_snapshot), error: true);
                UpdateProgress();
                UpdateLyrics();
            }
        }
        catch (Exception exception)
        {
            if (intent.IsCurrent && !_isClosing && dispatch == _seekDispatchVersion && _seekConfirmation.Fail(request))
            {
                ShowAudioFeedback("Panel.Feedback.SeekFailed", error: true);
                UpdateProgress();
                UpdateLyrics();
            }
            Debug.WriteLine($"[TaskbarFullPanelWindow] Seek request failed: {exception}");
        }
    }

    private async void NetEaseSeekAction_Click(object sender, RoutedEventArgs e)
    {
        var target = NetEaseSeekAction.TakeTarget(_snapshot, _mediaSessionService.CurrentSnapshot);
        HideAudioFeedback();
        if (target is { } action)
            await CommitSeekAsync(action.Seconds, allowNetEaseWindow: action.AllowNetEaseWindow,
                dismissNetEasePromotion: action.DismissNetEasePromotion);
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
        if (_displaySuspended || _isClosing || _isRefreshingAudio || (!force && (_deviceChangePending || now - _lastAudioRefreshAt < TimeSpan.FromSeconds(2))))
            return;
        _lastAudioRefreshAt = now;
        _isRefreshingAudio = true;
        var version = ++_audioRefreshVersion;
        var output = _audioMonitor.DefaultOutputVersion;
        var source = _snapshot.SourceId;
        var hadVolume = _currentVolume is not null;
        var previousDefault = (DeviceCombo.SelectedItem as AudioDeviceOption)?.Id;
        var sourceName = _snapshot.SourceName;
        var selection = _deviceApplyVersion;
        void Post(AudioReadPart part, Action apply)
        {
            void Commit()
            {
                if (_isClosing || Dispatcher.HasShutdownStarted || _interactionLifetime.IsCancellationRequested ||
                    output != _audioMonitor.DefaultOutputVersion || selection != _deviceApplyVersion)
                    return;
                if (part == AudioReadPart.Volume && (version != _audioRefreshVersion || source != _snapshot.SourceId))
                    return;
                apply();
            }
            if (Dispatcher.CheckAccess()) Commit();
            else if (!Dispatcher.HasShutdownStarted) _ = Dispatcher.BeginInvoke((Action)Commit);
        }

        try
        {
            await AudioRefresh.RunAsync(_audioInteractionService.GetDisplayDevicesAsync,
                token => _audioInteractionService.GetMediaVolume(source, sourceName, token),
                devices => Post(AudioReadPart.Devices, () =>
                {
                    EmptyDeviceNote.SetResourceReference(TextBlock.TextProperty, "Loc.Audio.Device.NoneAvailable");
                    ApplyDeviceOptions(devices);
                    if (previousDefault is not null && !_deviceChangePending && devices.Any(d => d.IsDefault) &&
                        !PanelAudioConfirmationPolicy.DeviceConfirmed(previousDefault, devices))
                        ShowAudioFeedback("Panel.Feedback.DeviceSwitched");
                }),
                volume => Post(AudioReadPart.Volume, () => ApplyAudioVolumeResult(volume, hadVolume)),
                part => Post(part, () =>
                {
                    if (part == AudioReadPart.Devices)
                    {
                        if (_listedOutputVersion != output)
                        {
                            _volumeOutputDeviceId = null;
                            ApplyDeviceOptions([]);
                        }
                        EmptyDeviceNote.SetResourceReference(TextBlock.TextProperty, "Loc.Audio.Device.ReadFailed");
                    }
                    else
                    {
                        ApplyAudioVolumeResult(null, false);
                        ShowAudioFeedback("Panel.FullPanel.VolumeUnavailable", error: true);
                    }
                }), _interactionLifetime.Token);
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        finally
        {
            _isRefreshingAudio = false;
            // A → B → A can retire this read even though the source ID matches again.
            if (!_isClosing && !Dispatcher.HasShutdownStarted && Dispatcher.CheckAccess() && IsVisible &&
                !_interactionLifetime.IsCancellationRequested && !_deviceChangePending &&
                ((_currentVolume is null && version != _audioRefreshVersion) || output != _audioMonitor.DefaultOutputVersion))
                _ = RefreshAudioCoreAsync(force: true);
        }
    }

    private void ApplyAudioVolumeResult(ApplicationVolumeSnapshot? volume, bool hadVolume)
    {
        _currentVolume = volume;
        ApplyVolumeToUi();
        if (hadVolume && volume is null)
            ShowAudioFeedback("Panel.Feedback.SessionUnavailable", error: true);
    }

    private void ApplyDeviceOptions(IReadOnlyList<AudioDeviceOption> devices)
    {
        var output = devices.FirstOrDefault(device => device.IsDefault);
        if (_volumeOutputDeviceId is not null &&
            !string.Equals(_volumeOutputDeviceId, output?.Id, StringComparison.OrdinalIgnoreCase))
        {
            // Retire a simultaneous read even if the endpoint notification is late.
            _audioRefreshVersion++;
            InvalidatePanelVolume();
        }
        _volumeOutputDeviceId = output?.Id;

        if (DeviceCombo.IsDropDownOpen && DeviceCombo.Items.Count > 0)
        {
            _deferredDevices = (_audioMonitor.DefaultOutputVersion, devices);
            return;
        }
        _isLoadingDevices = true;
        try
        {
            _listedOutputVersion = _audioMonitor.DefaultOutputVersion;
            DeviceCombo.ItemsSource = devices;
            DeviceCombo.SelectedItem = output;
        }
        finally { _isLoadingDevices = false; }
    }

    private void DeviceCombo_DropDownClosed(object? sender, EventArgs e)
    {
        ReviewPanelFocusAfterPopup();
        if (_deferredDevices is not { } deferred || _isClosing) return;
        _deferredDevices = null;
        if (_deviceChangePending) return;
        if (deferred.Output == _audioMonitor.DefaultOutputVersion) ApplyDeviceOptions(deferred.Devices);
        else _ = RefreshAudioCoreAsync(force: true);
    }

    private void OnAudioEnvironmentChanged()
    {
        if (Dispatcher.HasShutdownStarted || _isClosing || _displaySuspended)
            return;
        _ = Dispatcher.BeginInvoke(new Action(async () =>
        {
            if (_isClosing)
                return;
            if (_currentVolume is { } volume && volume.OutputVersion != _audioMonitor.DefaultOutputVersion)
                InvalidatePanelVolume();
            var version = ++_audioEnvironmentVersion;
            try
            {
                await Task.Delay(250, _interactionLifetime.Token);
                if (_isClosing || _displaySuspended || version != _audioEnvironmentVersion || _deviceChangePending)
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
        // 滚轮使用列表当时的端点，直接点选则明确指定了目标。 / A wheel uses the displayed list's origin. A click names its target.
        var output = delay > TimeSpan.Zero ? _listedOutputVersion : _audioMonitor.DefaultOutputVersion;
        var initialId = delay > TimeSpan.Zero
            ? DeviceCombo.Items.OfType<AudioDeviceOption>().FirstOrDefault(d => d.IsDefault)?.Id : null;
        bool Latest() => !_isClosing && version == _deviceApplyVersion && !_interactionLifetime.IsCancellationRequested;
        Task RefreshAfterDeviceAsync()
        {
            if (!Latest()) return Task.CompletedTask;
            _deviceChangePending = false;
            return RefreshAudioCoreAsync(force: true);
        }
        Task RestoreAsync()
        {
            HideAudioFeedback();
            return RefreshAfterDeviceAsync();
        }
        try
        {
            if (delay > TimeSpan.Zero)
                await Task.Delay(delay, _interactionLifetime.Token);
            if (!Latest()) return;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_interactionLifetime.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(4));
            bool Current() => Latest() && !timeout.IsCancellationRequested &&
                (delay == TimeSpan.Zero || output == _audioMonitor.DefaultOutputVersion);
            if (Current()) ShowAudioFeedback("Panel.Feedback.DeviceSwitching");
            var accepted = Current() && await _outputCommandQueue.RunAsync(async () =>
                await _audioInteractionService.SwitchOutputIfNeededAsync(device, output, initialId, Current, timeout.Token) is not null,
                Current, timeout.Token).WaitAsync(timeout.Token);
            if (!Latest()) return;
            if (!accepted)
            {
                await RestoreAsync();
                return;
            }

            var confirmedOutput = _audioMonitor.DefaultOutputVersion;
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
            if (!Latest()) return;
            if (confirmedOutput != _audioMonitor.DefaultOutputVersion)
            {
                await RestoreAsync();
                return;
            }
            ApplyDeviceOptions(devices);
            var confirmed = PanelAudioConfirmationPolicy.DeviceConfirmed(device.Id, devices);
            ShowAudioFeedback(confirmed ? "Panel.Feedback.DeviceSwitched" : "Panel.Feedback.DeviceFailed", error: !confirmed);
            // A separate mixer timeout must not turn a confirmed switch into a device error.
            if (Latest()) await RefreshAfterDeviceAsync();
        }
        catch (OperationCanceledException)
        {
            if (!_isClosing && version == _deviceApplyVersion)
            {
                ShowAudioFeedback("Panel.Feedback.DeviceFailed", error: true);
                await RefreshAfterDeviceAsync();
            }
        }
        catch (Exception exception)
        {
            if (!_isClosing && version == _deviceApplyVersion)
            {
                ShowAudioFeedback("Panel.Feedback.DeviceFailed", error: true);
                await RefreshAfterDeviceAsync();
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
        var edit = _audioInteractionService.BeginMediaEdit();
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
                _audioInteractionService.ApplyVolumeChange(volume, value, false, edit,
                    () => !timeout.IsCancellationRequested && version == Volatile.Read(ref _volumeApplyVersion))),
                () => IsCurrentVolumeWrite(version, source), timeout.Token).WaitAsync(timeout.Token);
            var actual = await Task.Run(_audioInteractionService.GetCurrentMediaVolume).WaitAsync(timeout.Token);
            if (!TryApplyVolumeReadback(version, source, PanelAudioConfirmationPolicy.SameProcess(volume.ProcessName, actual) ? actual : null))
                return;
            if (!_audioInteractionService.IsLatestEdit(edit)) return;
            var confirmed = volume.SameRoute(actual) && PanelAudioConfirmationPolicy.VolumeConfirmed(applied, volume.ProcessName, value, actual, preserveExternalMute: !volume.IsMuted);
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

    private bool TryApplyVolumeReadback(int version, string source, ApplicationVolumeSnapshot? actual)
    {
        if (!IsCurrentVolumeWrite(version, source))
            return false;
        _currentVolume = actual;
        ApplyVolumeToUi();
        return true;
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
        var edit = _audioInteractionService.BeginMediaEdit();
        var source = _snapshot.SourceId;
        ShowAudioFeedback("Panel.Feedback.AudioUpdating");
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_interactionLifetime.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            var applied = await RunSerializedAudioWriteAsync(() => Task.Run(() =>
                _audioInteractionService.ApplyVolumeChange(volume, null, target, edit,
                    () => !timeout.IsCancellationRequested && version == Volatile.Read(ref _volumeApplyVersion))),
                () => IsCurrentVolumeWrite(version, source), timeout.Token).WaitAsync(timeout.Token);
            var actual = await Task.Run(_audioInteractionService.GetCurrentMediaVolume).WaitAsync(timeout.Token);
            if (!TryApplyVolumeReadback(version, source, PanelAudioConfirmationPolicy.SameProcess(volume.ProcessName, actual) ? actual : null))
                return;
            if (!_audioInteractionService.IsLatestEdit(edit)) return;
            var confirmed = volume.SameRoute(actual) && PanelAudioConfirmationPolicy.MuteConfirmed(applied, volume.ProcessName, target, actual);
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

    private bool _showingPlaybackChange;

    private void ShowAudioFeedback(string key, bool error = false, params object[] values)
    {
        if (_isClosing || Dispatcher.HasShutdownStarted)
            return;
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.BeginInvoke(() => ShowAudioFeedback(key, error, values));
            return;
        }
        NetEaseSeekAction?.Dismiss();
        _showingPlaybackChange = key is "Panel.Feedback.Buffering" or "Panel.Feedback.Loading";
        var text = Translations.Format(key, values);
        var feedback = FindName("AudioFeedbackText") as TextBlock;
        var version = ++_feedbackVersion;
        if (feedback is not null)
        {
            feedback.Text = text;
            feedback.SetResourceReference(TextBlock.ForegroundProperty, error ? "HiFiDockInkStrongBrush" : "HiFiDockInkBrush");
            feedback.BeginAnimation(OpacityProperty, null);
            feedback.Opacity = 1;
            // With a clock present the seven-bar wait indicator owns this state. A fourth
            // line here would push the lyrics up and clip their translations.
            feedback.Visibility = _showingPlaybackChange && _snapshot.Duration > 0 &&
                PlaybackTimeHost?.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            if (_showingPlaybackChange && PlaybackWaitBars is not null)
                System.Windows.Automation.AutomationProperties.SetName(PlaybackWaitBars, text);
        }
        // Seek feedback and pointer time both live inside the card.
        _seekFeedbackActive = key.StartsWith("Panel.Feedback.Seek", StringComparison.Ordinal);
        if (!_showingPlaybackChange) _ = ExpireAudioFeedbackAsync(version, error ? 4200 : 2300);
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
                feedback.BeginAnimation(OpacityProperty, DisplayRefreshRatePolicy.AtCurrentRate(new DoubleAnimation(0, TimeSpan.FromMilliseconds(180))));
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
        NetEaseSeekAction?.Dismiss();
        _showingPlaybackChange = false;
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
            SetAudioDock(false, false);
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
            if (_audioDockOpen)
                CloseAudioLayer(e);
            else if (!DeviceCombo.IsDropDownOpen)
            {
                ReleasePanelPin();
                RequestClose();
                e.Handled = true;
            }
            return;
        }

        if (_audioDockOpen || DeviceCombo.IsDropDownOpen || !CantileverDockHost.IsEnabled)
            return;
        var action = PlaybackKeyboardRouting.Resolve(
            (Keyboard.FocusedElement ?? e.OriginalSource) as DependencyObject, e.Key, Keyboard.Modifiers, e.IsRepeat);
        if (!PanelKeyboardShortcutPolicy.IsAvailable(action, _sections))
            return;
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
        var activeTimeline = (_snapshot.IsPlaying && (_sections.MediaControlsVisible || PanelPreferences.LyricsVisible)) ||
            _seekConfirmation.IsPending || (_sections.MediaControlsVisible && (_isSeeking || _isKeyboardSeeking));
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
