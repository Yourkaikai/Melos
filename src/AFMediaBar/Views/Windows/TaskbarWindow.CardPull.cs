using System.Windows.Input;
using System.Windows.Controls;
using AFMediaBar.Classes.Utils;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Layout;
using AFMediaBar.Classes.Settings;
using static AFMediaBar.Classes.Interop.NativeMethods;
using PixelPoint = System.Drawing.Point;
using PixelRect = System.Drawing.Rectangle;

namespace AFMediaBar.Views.Windows;

public partial class TaskbarWindow
{
    private enum CardPhase { Idle, HoverDelay, Peeking, Pressed, Held }
    private CardPhase _cardPhase;
    private DispatcherTimer? _cardPulse;
    private Window? _peekWindow;
    private long _peekRequest;
    private PixelPoint _cardDown;
    private long _cardPressedAt;
    private TurntableGesture? _pullRoute;
    private ScaleTransform? _holdPressure;
    private (PixelPoint Point, bool LongPress)? _lastPullSample;
    private bool LongPressReady => Environment.TickCount64 - _cardPressedAt >= CapsuleCardGesture.HoldMs;
    private bool _pullFramesActive;
    private bool _suppressCardRelease;
    internal Func<bool>? HasOpenPanel { get; set; }

    private bool CanShowCardPeek => !_fullscreenGameFocused && CanPullCapsule;
    private bool CanFinishHiddenPull => (_taskbarMotionState.IsMoving || _taskbarMotionState.IsHidden) &&
        !_capsuleDisabled && !IsBackgroundPruned && !HostUnavailable && !_fullscreenCoversTaskbar &&
        SettingsManager.Current.TaskbarBarEnabled && _independentDock is { IsCurrent: true } &&
        TryGetConfirmedTaskbarViewport(out _);

    private bool CanPullCapsule => (CanAnchorPanel || _cardPhase == CardPhase.Held && CanFinishHiddenPull) && !_isDragging &&
        !PlayerMenu.IsOpen && !MediaControl.IsUpdateOverlayActive &&
        _lastSnapshot.IsConnected && !string.IsNullOrWhiteSpace(_lastSnapshot.Title);

    private static bool CapsulePreviewEnabled => !SettingsManager.Current.Interaction.HideCapsuleTrackPreview;
    private bool OverTrackText => MediaControl.IsCardPullTarget(Mouse.DirectlyOver as DependencyObject, false);

    private void ScheduleCardPhase(CardPhase phase, int delay)
    {
        _cardPhase = phase;
        if (_cardPulse is null)
        {
            _cardPulse = new DispatcherTimer(DispatcherPriority.Input, Dispatcher);
            _cardPulse.Tick += CardPulse;
        }
        _cardPulse.Stop();
        _cardPulse.Interval = TimeSpan.FromMilliseconds(delay);
        _cardPulse.Start();
    }

    private void Capsule_Enter(object sender, MouseEventArgs e) => TrackCardGesture(e);

    private void Capsule_Leave(object sender, MouseEventArgs e)
    {
        if (_cardPhase == CardPhase.Pressed && AdvanceCardPress()) return;
        if (_cardPhase != CardPhase.Held) CancelCardGesture();
    }

    private void Capsule_Wheel(object sender, MouseWheelEventArgs e)
    {
        if (_cardPhase is CardPhase.Pressed or CardPhase.Held) CancelCardGesture();
    }

    private bool TrackCardGesture(MouseEventArgs e)
    {
        if (_cardPhase == CardPhase.Held)
        {
            // Drain the newest position after this input event, without waiting for a render tick.
            RequestPullFrames();
            e.Handled = true;
            return true;
        }
        if (_cardPhase == CardPhase.Pressed)
        {
            bool keepPress = AdvanceCardPress();
            if (_cardPhase == CardPhase.Held) e.Handled = true;
            return keepPress;
        }
        if (e.LeftButton == MouseButtonState.Released && e.RightButton == MouseButtonState.Released &&
            CapsulePreviewEnabled && MediaControl.IsMouseOver && OverTrackText && CanShowCardPeek)
        {
            if (_cardPhase == CardPhase.Idle)
                ScheduleCardPhase(CardPhase.HoverDelay, CapsuleCardGesture.HoverMs);
        }
        else if (_cardPhase != CardPhase.Idle) CancelCardGesture();
        return false;
    }

    private void BeginCardHold(DependencyObject? source)
    {
        DismissCapsuleGuide();
        _suppressCardRelease = false;
        if (!CanPullCapsule || !MediaControl.IsCardPullTarget(source, true) ||
            Mouse.RightButton == MouseButtonState.Pressed || !GetCursorPos(out var cursor))
        {
            CancelCardGesture();
            return;
        }
        _cardDown = new(cursor.X, cursor.Y);
        _cardPressedAt = Environment.TickCount64;
        ScheduleCardPhase(CardPhase.Pressed, CapsuleCardGesture.PressMs);
        HideCardPeek();
        BeginPressure();
    }

    // A shrinking press can briefly lose IsMouseOver at the rim. Use the physical press
    // and a single pointer sample for both the long hold and directional pull instead.
    private bool AdvanceCardPress()
    {
        if (CanPullCapsule && !EscapeHeld && Mouse.Captured == null &&
            Mouse.LeftButton == MouseButtonState.Pressed && Mouse.RightButton != MouseButtonState.Pressed &&
            GetCursorPos(out var cursor) && TryGetConfirmedTaskbarViewport(out var viewport))
        {
            var intent = GameCapsuleGesture.ResolvePress(_cardDown, new(cursor.X, cursor.Y),
                CurrentTaskbarEdge, viewport.DpiScale, Environment.TickCount64 - _cardPressedAt);
            if (intent == GameCapsuleGesture.PressIntent.Wait) return true;
            if (intent == GameCapsuleGesture.PressIntent.Lift && BeginCapsulePull()) return true;
        }
        CancelCardGesture();
        return false;
    }

    private bool BeginCapsulePull()
    {
        if (Mouse.Captured != null || (_mediaBarLeftPressId != 0 && _leftWheelPress == _mediaBarLeftPressId) ||
            !Mouse.Capture(MediaControl,CaptureMode.Element)) return false;
        _isDragPending = false;
        _suppressCardRelease = true;
        // Keep the existing input timer for slow or suspended rendering, lost button-up,
        // Escape and expiring throw hints. Both paths ignore positions already processed.
        ScheduleCardPhase(CardPhase.Held, 16);
        HideCardPeek();
        _pullRoute = new(_cardDown,MonitorUtil.GetMonitors()) { FromCapsule = true };
        _pullRoute.Sample(_cardDown,Environment.TickCount64);
        var press = MediaControl.PointFromScreen(new Point(_cardDown.X,_cardDown.Y));
        _pullAnchor = Math.Clamp(press.X/Math.Max(1,MediaControl.ActualWidth),.04,.96);
        if (_pulling != null) RequestPullFrames();
        else Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(PrepareCardPull));
        return true;
    }

    // Prepare at the start of the fold, outside Explorer input and WPF's rendering callback.
    // The window stays transparent and passive until the press actually becomes a pull.
    private void PrepareCardPull()
    {
        if (_cardPhase is not (CardPhase.Pressed or CardPhase.Held) || !CanPullCapsule || _pulling != null) return;
        var press = _cardPressedAt;
        var screen = MonitorUtil.GetMonitorAt(new() { X = _cardDown.X, Y = _cardDown.Y });
        var window = new GameCapsuleWindow(0, screen, _mediaSessions);

        // While folding, give input and rendering a turn between loading the control
        // and showing the transparent HWND. A directional pull has no idle time to spare.
        if (_cardPhase == CardPhase.Pressed)
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(ShowPrepared));
        else ShowPrepared();

        bool Stale() => _cardPhase is not (CardPhase.Pressed or CardPhase.Held) ||
            press != _cardPressedAt || _pulling != null || !CanPullCapsule;

        void ShowPrepared()
        {
            if (Stale()) { window.Close(); return; }
            try { PresentCapsule(window); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                if (!Stale()) CancelCardGesture();
                AppLogService.Current?.Warn("Taskbar", $"Pull unavailable: {ex.GetType().Name}");
                return;
            }
            // Showing a native window can itself deliver a release or a change of track.
            if (Stale()) { window.Close(); return; }
            _pulling = window;
            if (_cardPhase == CardPhase.Held) RequestPullFrames();
        }
    }

    private void RequestPullFrames()
    {
        if (_pulling == null) return;
        QueuePullSample();
        if (_pullFramesActive) return;
        _pullFramesActive = true;
        CompositionTarget.Rendering += PullFrame;
    }

    private void StopPullFrames()
    {
        if (!_pullFramesActive) return;
        _pullFramesActive = false;
        CompositionTarget.Rendering -= PullFrame;
        _pullSample?.Abort();
        _pullSample = null;
    }

    private DispatcherOperation? _pullSample;

    private void PullFrame(object? sender, EventArgs e) => QueuePullSample();

    private void QueuePullSample()
    {
        // Share one pending read across input and render events. Native moves can re-enter WPF.
        _pullSample ??= Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(SamplePullFrame));
    }

    private void SamplePullFrame()
    {
        if (_cardPhase != CardPhase.Held || _pulling == null || !MediaControl.IsMouseCaptured)
        {
            StopPullFrames();
            return;
        }
        var pending = _pullSample;
        try
        {
            if (!GetCursorPos(out var cursor) || !SamplePullPosition(new PixelPoint(cursor.X, cursor.Y)))
                StopPullFrames();
        }
        finally
        {
            if (ReferenceEquals(pending, _pullSample)) _pullSample = null;
        }
    }

    // The taskbar child does not activate or receive keyboard focus.
    private static bool EscapeHeld => (GetAsyncKeyState(0x1B) & 0x8000) != 0;

    private async void CardPulse(object? sender, EventArgs e)
    {
        try { await AdvanceCardPulseAsync(); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            CancelCardGesture();
            AppLogService.Current?.Warn("Taskbar", $"Preview unavailable: {ex.GetType().Name}");
        }
    }

    private async Task AdvanceCardPulseAsync()
    {
        if (_cardPhase == CardPhase.Idle) return;
        if (!CanPullCapsule || EscapeHeld || Mouse.RightButton == MouseButtonState.Pressed)
        {
            CancelCardGesture();
            return;
        }

        switch (_cardPhase)
        {
            case CardPhase.HoverDelay:
            case CardPhase.Peeking:
                if (!CanShowCardPeek || !CapsulePreviewEnabled || !OverTrackText || Mouse.LeftButton == MouseButtonState.Pressed || HasOpenPanel?.Invoke() == true)
                {
                    CancelCardGesture();
                    return;
                }
                if (_cardPhase == CardPhase.HoverDelay)
                {
                    ScheduleCardPhase(CardPhase.Peeking, 120);
                    // A hover can create a layered HWND before any click. Probe the actual
                    // taskbar off-thread once per dwell, never at the hint refresh rate.
                    long request = ++_peekRequest;
                    bool ready = await CheckPanelHostAsync();
                    if (request != _peekRequest || _cardPhase != CardPhase.Peeking) return;
                    if (!ready || !CanShowCardPeek || !OverTrackText || !CapsulePreviewEnabled || EscapeHeld ||
                        Mouse.LeftButton != MouseButtonState.Released || Mouse.RightButton != MouseButtonState.Released ||
                        HasOpenPanel?.Invoke() == true)
                    {
                        CancelCardGesture();
                        return;
                    }
                    ShowCardPeek();
                }
                else if (_peekWindow?.Content is TrayPreviewContent content)
                    UpdatePeekContent(content, hintOnly: true);
                break;
            case CardPhase.Pressed:
                if (!AdvanceCardPress() || _cardPhase != CardPhase.Pressed) return;
                var remaining = CapsuleCardGesture.RemainingHold(Environment.TickCount64 - _cardPressedAt);
                ScheduleCardPhase(CardPhase.Pressed, Math.Max(1, remaining));
                PrepareCardPull();
                break;
            case CardPhase.Held:
                if (!MediaControl.IsMouseCaptured || !GetCursorPos(out var cursor))
                {
                    CancelCardGesture();
                    return;
                }
                var point = new PixelPoint(cursor.X, cursor.Y);
                // A non-activating taskbar host might never receive the final WM_LBUTTONUP
                // when the pointer ends over another process. Always release capture.
                if ((GetAsyncKeyState(SystemParameters.SwapButtons ? 2 : 1) & 0x8000) == 0)
                {
                    FinishCardGesture(point);
                    return;
                }
                if (SamplePullPosition(point)) RequestPullFrames();
                break;
        }
    }

    private bool SamplePullPosition(PixelPoint point)
    {
        // A slow pull can stop just past the rim before the long hold completes.
        // Recheck that stationary point once when the hold matures.
        var sample = (Point: point, LongPress: LongPressReady);
        if (sample == _lastPullSample)
        {
            _pulling?.CheckHeldPosition();
            // A flick can expire even if the mouse sends no more moves.
            if (_pullRoute is not { Target: not null } route || route.Hint == "Turntable.Here") return false;
            string before = route.Hint;
            route.Sample(point, Environment.TickCount64);
            if (before == route.Hint) return false;
        }
        _lastPullSample = sample;
        FollowCardPull(point, sample.LongPress);
        return true;
    }

    private void UpdatePeekContent(TrayPreviewContent content, bool hintOnly)
    {
        if (!hintOnly) content.UpdateSong(_lastSnapshot);
        if (MediaControl.CompactVerticalLyric is { Length: > 0 } lyric)
            content.UpdateHint(lyric);
        else
            content.ShowFeedback(MediaControl.CardPeekFeedback);
    }

    private void RefreshCardPeek()
    {
        if (!_lastSnapshot.IsConnected || string.IsNullOrWhiteSpace(_lastSnapshot.Title))
            CancelCardGesture();
        else if (_peekWindow?.Content is TrayPreviewContent content)
            UpdatePeekContent(content, hintOnly: false);
    }

    private void ShowCardPeek()
    {
        using var operation = new UiFreezeWatchdog.Operation("Taskbar.Preview");
        DismissCapsuleGuide();
        if (_peekWindow != null) { RefreshCardPeek(); return; }
        var content = new TrayPreviewContent { Opacity = 0 };
        var window = _peekWindow = TrayTrackPreview.CreateWindow(content);
        RefreshCardPeek();
        MediaControl.SetCardPeekVisible(true);
        TrayTrackPreview.PreparePassiveWindow(window);
        if (_peekWindow != window) return;
        using (new UiFreezeWatchdog.Operation("Taskbar.PreviewShow"))
            window.Show();
        if (_peekWindow != window) return;
        TaskbarPopupPlacement.PositionFlyout(window, content, GetMediaBarScreenPhysicalBounds(),
            content.Width, content.Height, false, CurrentTaskbarEdge);
        if (_peekWindow == window) content.Reveal();
    }

    private void HideCardPeek()
    {
        if (_peekWindow == null) return;
        RetireCardPeek(ref _peekWindow);
        MediaControl.SetCardPeekVisible(false);
    }

    internal static void RetireCardPeek(ref Window? current)
    {
        if (current is not { } window) return;
        current = null;
        // Release ownership now, then retire only this preview after the mouse
        // callback returns. A stream of input must not leave it over the card.
        window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (!window.IsVisible) { window.Close(); return; }
            using var operation = new UiFreezeWatchdog.Operation("Panel.ClosePreview");
            if (window.Content is TrayPreviewContent preview) preview.Retire(window);
            else window.Close();
        }));
    }

    private static DoubleAnimation LiftTween(double from, double to, int ms)
    {
        var motion = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(ms))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }
        };
        DisplayRefreshRatePolicy.ApplyDesiredFrameRate(motion);
        return motion;
    }

    private void BeginPressure()
    {
        if (!MotionPolicy.ResolveCurrent().UseDecorativeEffects || MediaControl.ActualWidth < 78 ||
            MediaControl.ActualHeight is < 18 or > 80) return;
        var hand = MediaControl.PointFromScreen(new Point(_cardDown.X, _cardDown.Y));
        var press = _holdPressure ??= new ScaleTransform();
        // On a quick second click start at the current compression.
        if (MediaControl.RenderTransform is ScaleTransform prior && prior != press)
        {
            press.ScaleX = press.ScaleY = prior.ScaleX;
            press.CenterX = prior.CenterX;
        }
        if (press.ScaleX == 1) press.CenterX = Math.Clamp(hand.X, 0, MediaControl.ActualWidth);
        press.CenterY = MediaControl.ActualHeight / 2;
        MediaControl.RenderTransform = press;
        MediaControl.PressToLift(press,press.CenterX/MediaControl.ActualWidth);
    }

    private bool _lifted;
    private void ShowLift(bool lifted)
    {
        if (_lifted == lifted) return;
        _lifted = lifted;
        double prior = MediaControl.Opacity;
        MediaControl.BeginAnimation(OpacityProperty,null);
        if (lifted) MediaControl.Opacity = .18;
        else MediaControl.ClearValue(OpacityProperty);
        if (!IsVisible || !MotionPolicy.ResolveCurrent().UseDecorativeEffects || SystemParameters.HighContrast) return;
        var blend = LiftTween(prior,MediaControl.Opacity,lifted ? 96 : 150);
        blend.FillBehavior = FillBehavior.Stop;
        MediaControl.BeginAnimation(OpacityProperty,blend);
    }

    private void ReleasePressure()
    {
        MediaControl.EndLift(_cardPhase == CardPhase.Idle);
        if (_holdPressure is not { } press) return;
        _holdPressure = null;
        if ((press.ScaleX == 1 && press.ScaleY == 1) || !IsVisible)
        {
            if (ReferenceEquals(MediaControl.RenderTransform, press))
                MediaControl.ClearValue(RenderTransformProperty);
            return;
        }
        var release = LiftTween(press.ScaleX, 1, 158);
        release.Completed += (_, _) =>
        {
            if (_holdPressure == null && ReferenceEquals(MediaControl.RenderTransform, press))
                MediaControl.ClearValue(RenderTransformProperty);
        };
        press.BeginAnimation(ScaleTransform.ScaleXProperty, release);
        press.BeginAnimation(ScaleTransform.ScaleYProperty, LiftTween(press.ScaleY, 1, 158));
    }

    private bool FollowCardPull(PixelPoint point, bool longPress, TurntableGesture? route = null)
    {
        if (!TryGetConfirmedTaskbarViewport(out var viewport)) return false;
        var bar = viewport.ClientOnScreen;
        var bounds = PixelRect.FromLTRB(bar.Left,bar.Top,bar.Right,bar.Bottom);
        var inward = CapsuleCardGesture.InwardDistance(bounds,CurrentTaskbarEdge,point,viewport.DpiScale);
        if (route == null)
        {
            route = _pullRoute;
            route?.Sample(point,Environment.TickCount64);
        }
        bool outside = _pulling is { Opacity: > 0 };
        if (bounds.Contains(point) || (outside && IsCardReturnTarget(point)) ||
            (route?.Target == null && !CapsuleCardGesture.CanDrop(inward, outside, false, longPress)))
        {
            _pulling?.Park();
            ShowLift(false);
            return false;
        }
        if (_pulling == null || _pulling.Opacity == 0)
        {
            if (_pulling == null)
            {
                var phase = _cardPhase;
                var press = _cardPressedAt;
                var created = CreateCapsule(0, MonitorUtil.GetMonitorAt(new() { X=point.X,Y=point.Y }));
                if (phase != _cardPhase || press != _cardPressedAt || _pulling != null ||
                    HostUnavailable || IsBackgroundPruned || _capsuleDisabled || !_lastSnapshot.IsConnected)
                {
                    created.Close();
                    return false;
                }
                _pulling = created;
            }
            _pulling.LiftFrom(MediaControl,_pullAnchor,route?.Screens);
        }
        _pulling.Follow(point,_pullAnchor,route?.Target == null ? null : route.Hint);
        if (_cardPhase == CardPhase.Held) ShowLift(true);
        return true;
    }

    internal static bool IsCardReturnTarget(PixelPoint cursor)
    {
        if (Application.Current is not { } app) return false;
        foreach (var window in app.Windows.OfType<TaskbarWindow>())
        {
            if (!(window.CanAnchorPanel || window.HiddenByFloatingCapsule && window.CanPresentDock) ||
                !window.TryGetConfirmedTaskbarViewport(out var viewport)) continue;
            var bar = viewport.ClientOnScreen;
            if (PixelRect.FromLTRB(bar.Left, bar.Top, bar.Right, bar.Bottom).Contains(cursor)) return true;
        }
        return false;
    }

    private bool ReleaseCardHold()
    {
        bool consume = _suppressCardRelease;
        _suppressCardRelease = false;
        if (_cardPhase != CardPhase.Held)
        {
            CancelCardGesture();
            return consume;
        }
        var release = CanPullCapsule && !EscapeHeld && GetCursorPos(out var cursor)
            ? new PixelPoint(cursor.X, cursor.Y) : (PixelPoint?)null;
        FinishCardGesture(release);
        return true;
    }

    private void CancelCardGesture() => FinishCardGesture(null);

    private void FinishCardGesture(PixelPoint? release)
    {
        if (_cardPhase == CardPhase.Idle) return;
        bool held = _cardPhase == CardPhase.Held;
        if (_cardPhase == CardPhase.Pressed) ReleasePressure();
        _cardPhase = CardPhase.Idle;
        _cardPulse?.Stop();
        StopPullFrames();
        bool longPress = LongPressReady;
        _lastPullSample = null;
        var capsule = _pulling;
        var route = _pullRoute;
        if (release is { } final) route?.Sample(final, Environment.TickCount64);
        _pullRoute = null;
        _pulling = null;
        if (held)
        {
            ReleasePressure();
            ShowLift(false);
            if (MediaControl.IsMouseCaptured) MediaControl.ReleaseMouseCapture();
        }
        // Keep native Show/Close and settings writes outside child HWND input callbacks.
        HideCardPeek();
        if (!held && capsule == null && release == null) return;
        var press = _cardPressedAt;
        Dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(() =>
        {
            if (release is { } point && press == _cardPressedAt && _cardPhase == CardPhase.Idle && (CanPullCapsule || CanFinishHiddenPull && _lastSnapshot.IsConnected))
            {
                _pulling = capsule;
                bool commit = FollowCardPull(point, longPress, route);
                var finalWindow = _pulling;
                _pulling = null;
                LandCapsule(finalWindow,commit,route);
                HideCardPeek();
            }
            else LandCapsule(capsule,false,null);
            if (held && _cardPhase == CardPhase.Idle && CanFinishHiddenPull)
                ApplyTaskbarPresentationState(_taskbarMotionState);
        }));
    }
}
