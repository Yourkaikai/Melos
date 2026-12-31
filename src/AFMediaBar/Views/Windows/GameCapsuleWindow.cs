using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Services.Layout;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Utils;
using AFMediaBar.Components;
using Pixel = System.Drawing.Point;
using AFMediaBar.Classes.Services;
using AFMediaBar.Resources;

namespace AFMediaBar.Views.Windows;

// An independent instance of the actual taskbar control survives Explorer
// hiding its taskbar. By default only the low-frequency lyric clock stays awake.
internal sealed partial class GameCapsuleWindow : Window
{
    private readonly TaskBarMediaControl _bar;
    private readonly DispatcherTimer _watch = new() { Interval = TimeSpan.FromMilliseconds(80) };
    private readonly ScaleTransform _press = new(), _arrival = new();
    private readonly Grid _face = new();
    private readonly MediaSessionService _media;
    private readonly MonitorUtil.MonitorInfo _screen;
    private readonly nint _foreground;
    private MonitorUtil.MonitorInfo _current;
    private double _anchorX, _anchorY;
    private string? _lastCue;
    private double _dpi;
    private nint _handle;
    private Pixel _position, _start, _origin, _last;
    private bool _moving, _closed;
    private readonly DesktopPointerAvoidance _pointerAvoidance = new();
    private readonly TextBlock _cue = new()
    {
        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
        TextAlignment = TextAlignment.Center,
        FontSize = 13, FontWeight = FontWeights.Medium, Foreground = Brushes.White,
        IsHitTestVisible = false, Visibility = Visibility.Collapsed
    };
    private TurntableGesture? _route;
    internal bool Automatic => _foreground != 0;
    private bool _unlocked, _playbackOnly;
    private Button? _pressedButton;
    private int _pressedSourceVersion;
    private nint _pressedForeground;
    private readonly Func<(nint Foreground, bool CursorVisible)> _readFullscreenPointer;
    private nint? _fullscreenDragOwner;
    private int _dropChecks;
    private const int TrackGapMs = 1200;
    private const int TrackTitleMs = 2400;
    private long? _inactiveDeadline;
    private bool _awaitingTrack;
    private bool _exclusiveFullscreen;
    private bool _gameForeground;
    private long _showTitleUntil, _pointerReturnAt;
    private readonly GameTrackNotice _notice;
    private bool _yielding, _noticeFading;
    private double _contentWidth;
    private const int FadeOutMs = 190;
    private bool NoticeOnly => Automatic && SettingsManager.Current.TaskbarExperience.TrackNoticeOnly;
    private bool CanYield => Automatic && !_fullscreenDragOwner.HasValue &&
        SettingsManager.Current.TaskbarExperience.GameModeEnabled && !FullscreenInputAllowed;
    private bool _restoreGameAnchorPending;
    private MediaSnapshot? _snapshot, _atPress;
    internal TaskBarMediaControl Controls => _bar;
    internal Action? OpenSettings { get; set; }
    internal Func<GameCapsuleWindow, int, bool>? VolumeWheelRequested { get; set; }
    private readonly DispatcherTimer _volumeHold = new() { Interval = TimeSpan.FromMilliseconds(1050) };
    private Viewbox? _volumeReadout;
    private bool _overlayPress;
    private double _gameWidth;
    private bool Compact => Automatic && SettingsManager.Current.TaskbarExperience.OverlayCompact;

    internal static bool CanShowTrack(MediaSnapshot? track, in TaskbarExperienceSettings options) =>
        track is { IsConnected: true } && (track.IsPlaying || options.OverlayKeepPaused);

    private bool EligibleForOverlay => Automatic ? SettingsManager.Current.TaskbarExperience.OverlayEnabled :
        SettingsManager.Current.TaskbarExperience.ShowOnFullscreen(_gameForeground);

    internal bool FullscreenInputAllowed => !_exclusiveFullscreen && EligibleForOverlay &&
        SettingsManager.Current.TaskbarExperience.OverlayClickable;

    internal bool FullscreenMotionActive => (Automatic || _passive) && !_exclusiveFullscreen && !_awaitingTrack && !_yielding &&
        _snapshot is { IsConnected: true, IsPlaying: true } &&
        EligibleForOverlay && SettingsManager.Current.TaskbarExperience.OverlayMotion;

    private void SyncMotion()
    {
        // Only this foreground surface may opt back in. Host visibility, power
        // saving and reduced motion are still enforced by the control itself.
        bool suspend = (Automatic || _passive) && !FullscreenMotionActive;
        _bar.SetFullscreenGameSuspension(suspend, suspend);
    }

    internal void SetExclusiveFullscreen(bool reported)
    {
        if (_closed || _exclusiveFullscreen == reported) return;
        _exclusiveFullscreen = reported;
        SyncMotion();
        if (_yielding && !CanYield) YieldToPointer(false, Environment.TickCount64);
        if (Automatic && _handle != 0) AcceptDrag(false, FullscreenInputAllowed);
    }

    private void FitGameWidth()
    {
        if (!Automatic || _gameWidth <= 0 || _closed) return;
        var cap = Math.Clamp(_screen.monitorArea.Width / _dpi - 20, 1, 560);
        double width = Compact ? (FullscreenInputAllowed ? 340 : 260) : _gameWidth;
        if (NoticeOnly && _contentWidth > 0) width = Math.Clamp(_contentWidth, 112, 352);
        _bar.ApplyPrimaryLength(Math.Min(cap, Math.Max(_bar.MinimumPrimaryLength, width)));
    }
    private FloatingCapsuleSettingsWindow? _preferences;
    private readonly Border _back = new() { CornerRadius = new CornerRadius(80) };
    private static readonly SolidColorBrush Dark = Underlay(18,21,26), Pale = Underlay(246,246,244);

    private static SolidColorBrush Underlay(byte r,byte g,byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(206,r,g,b));
        brush.Freeze();
        return brush;
    }

    internal GameCapsuleWindow(nint foreground, MonitorUtil.MonitorInfo screen, MediaSessionService media,
        GameTrackNotice? notice = null, Func<(nint Foreground, bool CursorVisible)>? readFullscreenPointer = null)
    {
        _readFullscreenPointer = readFullscreenPointer ??
            (static () => (NativeMethods.GetForegroundWindow(), NativeMethods.TryGetVisibleCursor(out _)));
        _bar = new TaskBarMediaControl { IsHitTestVisible = false, IsAutomaticOverlay = foreground != 0 };
        _notice = notice ?? new();
        AFMediaBar.Resources.Translations.LanguageChanged += RefreshResizeTooltip;
        _foreground = foreground;
        _screen = _current = screen;
        _media = media;
        _dpi = Math.Max(1,screen.dpiX/96d);
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowActivated = ShowInTaskbar = Focusable = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;
        if (Automatic || !Animate) Content = _back;
        else
        {
            // Fixed, transparent clearance for the album. No HWND resizing on a drag.
            _back.Margin = new Thickness(0, 12, 0, 12);
            _carryLayer = new Canvas { IsHitTestVisible = false };
            Content = new Grid { Children = { _back, _carryLayer } };
        }
        _face.Children.Add(_bar);
        _pointerAvoidance.HiddenChanged += hidden =>
        {
            if (_closed) return;
            _bar.ApplyHostVisibilitySuspension(hidden);
            _bar.NotifyAudioPresentationChanged();
        };
        if (!Automatic)
        {
            MouseEnter += (_, _) =>
            {
                if (_unlocked && !_passive && TransportAvailable && !_dragGrip.HasValue &&
                    !_animating && _preferences == null) _pointerAvoidance.TryHide(this);
            };
            var rail = new ProgressSurface(this) { Background = Brushes.Transparent, Cursor = Cursors.Hand };
            _bar.AttachProgressInput(rail);
            _face.Children.Add(rail);
        }
        _face.Children.Add(new TransportSurface(this) { Background = Brushes.Transparent, Cursor = Cursors.Hand });
        _face.Children.Add(_cue);
        _back.Child = _face;
        _back.SizeChanged += (_, e) =>
        {
            _back.CornerRadius = new CornerRadius(e.NewSize.Height / 2);
            // A narrow passive overlay can grow when the transport becomes
            // usable again. Keep its right edge on the same monitor.
            if (Automatic && Opacity > 0) QueueGameAnchorRestore();
        };
        _back.RenderTransformOrigin = new(.5,.5);
        _back.RenderTransform = new TransformGroup { Children = { _press, _arrival } };
        _watch.Tick += Poll;
        _volumeHold.Tick += EndVolumeReadout;
        _manualGap.Tick += (_, _) =>
        {
            _manualGap.Stop();
            if (_closed) return;
            if (!SettingsManager.Current.TaskbarExperience.FloatingCapsuleEnabled) Close();
            else Update(MediaSnapshot.Disconnected);
        };
    }

    internal bool Matches(nint foreground, MonitorUtil.MonitorInfo screen) => _foreground == foreground &&
        _screen.monitorArea == screen.monitorArea && _screen.dpiX == screen.dpiX && _screen.dpiY == screen.dpiY;

    internal void Present(MediaSnapshot snapshot, double width, TaskBarMediaControl? dock = null)
    {
        if (Automatic)
        {
            _exclusiveFullscreen = TaskbarWindow.IsExclusiveFullscreenReported();
            _bar.SetGameText(Compact, NoticeOnly, NoticeOnly);
            _bar.SetFullscreenTransport(FullscreenInputAllowed);
        }
        _bar.ApplyFloatingLayout(Automatic ? null : dock);
        _bar.ApplyAppearanceSettings();
        Update(snapshot);
        var area = _screen.monitorArea;
        if (Automatic)
        {
            _bar.DesiredSizeChanged += (_, e) =>
            {
                _contentWidth = e.Request.Width;
                FitGameWidth();
            };
            if (SettingsManager.Current.TaskbarExperience.OverlayClickable)
                width = Math.Max(288, width);
            _gameWidth = width is >= 160 and <= 560 ? width : 328;
            _bar.RefreshDesiredSize();
            FitGameWidth();
        }
        else
        {
            var settings = SettingsManager.Current.TaskbarExperience.Normalize();
            _preferredWidth = settings.FloatingCapsuleWidth;
            _back.Opacity = settings.FloatingCapsuleOpacityPercent / 100d;
            ApplyWidth(_preferredWidth);
        }
        if (area.Width > 0 && area.Height > 0 && double.IsNaN(Left) && double.IsNaN(Top))
        {
            double system = Math.Max(1, NativeMethods.GetDpiForSystem() / 96d);
            Left = (area.Left + area.Width * .25) / system;
            Top = (area.Top + area.Height * .25) / system;
        }
        TrayTrackPreview.PreparePassiveWindow(this);
        _handle = new WindowInteropHelper(this).Handle;
        if (HwndSource.FromHwnd(_handle) is { } source)
        {
            source.AddHook(CapsuleWindowProc);
            source.DpiChanged += WindowHelper.OnPassiveWindowDpiChanged;
        }
        Opacity = 0;
        Show();
        UpdateLayout();
        if (!Automatic) _dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        // A manual capsule stays transparent until LiftFrom positions it at the grip.
        if (Automatic)
        {
            _goal = GameCapsuleGesture.Restore(SettingsManager.Current.TaskbarExperience.OverlayPosition,
                area, (int)Math.Ceiling(ActualWidth * _dpi), (int)Math.Ceiling(ActualHeight * _dpi), _dpi);
            MoveTo(_goal);
            ConfirmPosition(_goal);
            if (CanYield && PointerNearSurface()) YieldToPointer(true, Environment.TickCount64);
            Opacity = 1;
            AcceptDrag(false, FullscreenInputAllowed);
            if (!_yielding && Animate) _back.BeginAnimation(OpacityProperty,DisplayRefreshRatePolicy.AtCurrentRate(new DoubleAnimation(0,1,TimeSpan.FromMilliseconds(175))
                { FillBehavior = FillBehavior.Stop }));
            _watch.Start();
        }
        else
        {
            if (NativeMethods.GetWindowRect(_handle, out var bounds)) _position = new(bounds.Left, bounds.Top);
            FocusLyricsWindow.PresentationChanged += SyncFocus;
        }
    }

    private IntPtr CapsuleWindowProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // Resizing a layered HWND inside its SetWindowPos can synchronously
        // wait on WPF's render thread (SyncFlush or CompleteRender). Keep
        // a fixed physical grip through the crossing. A desktop drop applies
        // the destination DPI after the move, outside the native callback.
        const int wmSettingChange = 0x001A, spiSetWorkArea = 0x002F;
        if (!Automatic && _landed && (message == NativeMethods.WM_DISPLAYCHANGE ||
            message == NativeMethods.WM_DPICHANGED && _dragGrip == null && !_animating ||
            message == wmSettingChange && wParam == spiSetWorkArea))
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(RecoverDesktopPosition));
        if (message == NativeMethods.WM_DPICHANGED && !Automatic && hwnd == _handle &&
            (_dragGrip.HasValue || _inFlight || _returning || _animating))
        {
            handled = true;
            return IntPtr.Zero;
        }
        if (_playbackOnly && HandleFullscreenTransport(message, wParam, lParam))
        {
            handled = true;
            return IntPtr.Zero;
        }
        if ((!_playbackOnly && !_unlocked) || message != 0x0021) return IntPtr.Zero; // WM_MOUSEACTIVATE
        handled = true;
        return new IntPtr(3); // MA_NOACTIVATE, deliver the click without switching focus.
    }

    private void RecoverDesktopPosition()
    {
        if (_closed || !_landed || _returning || _inFlight || _landing || _dragGrip.HasValue) return;
        var saved = SettingsManager.Current.TaskbarExperience.FloatingCapsulePosition;
        var screen = GameCapsuleGesture.DesktopScreen(MonitorUtil.GetMonitors(), saved?.DeviceId, _current.deviceId);
        if (screen.monitorArea.Width <= 0 || screen.monitorArea.Height <= 0) return;
        StopMotion();
        _current = screen;
        _dpi = screen.dpiX > 0 ? screen.dpiX / 96d : VisualTreeHelper.GetDpi(this).DpiScaleX;
        ApplyWidth(_preferredWidth);
        RestoreAnchor(saved);
        SyncFocus();
    }

    private readonly DispatcherTimer _manualGap = new() { Interval = TimeSpan.FromMilliseconds(TrackGapMs) };

    internal void DeferManualDisconnect()
    {
        if (Automatic || _closed || _manualGap.IsEnabled || _snapshot?.IsConnected != true) return;
        _awaitingTrack = true;
        CancelTransportPress();
        _bar.CancelProgressScrub(immediate: true);
        _manualGap.Start();
        SyncMotion();
        SyncFocus();
    }

    internal void DeferDisconnect()
    {
        if (!Automatic || _closed || _awaitingTrack) return;
        _awaitingTrack = true;
        _inactiveDeadline ??= Environment.TickCount64 + TrackGapMs;
        HideVolumeReadout();
        CancelTransportPress();
        SyncMotion();
    }

    internal void Update(MediaSnapshot snapshot, bool refreshPresentation = false)
    {
        if (Automatic)
        {
            // A transition can alternate between "paused" and "disconnected".
            // Repeated snapshots must not extend the grace period.
            if (!snapshot.IsConnected) { DeferDisconnect(); return; }
            _awaitingTrack = false;
            if (CanShowTrack(snapshot, SettingsManager.Current.TaskbarExperience)) _inactiveDeadline = null;
            else _inactiveDeadline ??= Environment.TickCount64 + TrackGapMs;
            bool compact = Compact;
            bool notice = NoticeOnly;
            long now = Environment.TickCount64;
            if (notice) _notice.Observe(_foreground, snapshot, now);
            if (_noticeFading && (!notice || now < _notice.HideAt - FadeOutMs))
            {
                _noticeFading = false;
                if (!_yielding) FadeGameSurface(1, 115);
            }
            if (!compact || notice) _showTitleUntil = 0;
            else if (_snapshot is { IsConnected: true } && !SameTrack(_snapshot, snapshot))
                _showTitleUntil = Environment.TickCount64 + TrackTitleMs;
            _bar.SetGameText(compact, notice || !snapshot.IsPlaying || _showTitleUntil != 0, notice);
        }
        if (snapshot.IsConnected)
        {
            _awaitingTrack = false;
            _manualGap.Stop();
        }
        if (_volumeHold.IsEnabled && !SameTrack(_snapshot, snapshot)) HideVolumeReadout();
        if (_atPress != null && !SameTrack(_atPress, snapshot)) CancelTransportPress();
        _snapshot = snapshot;
        SyncMotion();
        if (refreshPresentation || !_bar.TryApplyTimelineSnapshot(snapshot)) _bar.UpdateSongInfo(snapshot);
        if (_pressedButton is { IsEnabled: false } or { IsVisible: false }) CancelTransportPress();
        UpdateBackdrop();
        ShowStandby(!snapshot.IsConnected);
        if (_passive) SyncFocus();
    }

    internal void RefreshPresentation()
    {
        if (_yielding && !CanYield) YieldToPointer(false, Environment.TickCount64);
        if (_snapshot is { } current && !_awaitingTrack) Update(current, refreshPresentation: true);
        else { SyncMotion(); UpdateBackdrop(); }
        if (!Automatic || _closed || _fullscreenDragOwner.HasValue || !IsLoaded) return;
        AcceptDrag(false, FullscreenInputAllowed);
        FitGameWidth();
        QueueGameAnchorRestore();
    }

    private void QueueGameAnchorRestore()
    {
        if (_restoreGameAnchorPending || _closed || _fullscreenDragOwner.HasValue || !IsLoaded) return;
        _restoreGameAnchorPending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(RestoreGameAnchor));
    }

    private void RestoreGameAnchor()
    {
        _restoreGameAnchorPending = false;
        if (_closed || _fullscreenDragOwner.HasValue || !IsLoaded) return;
        var restored = GameCapsuleGesture.Restore(SettingsManager.Current.TaskbarExperience.OverlayPosition,
            _screen.monitorArea, (int)Math.Ceiling(ActualWidth * _dpi), (int)Math.Ceiling(ActualHeight * _dpi), _dpi);
        if (restored == _goal) return;
        _goal = restored;
        MoveTo(_goal);
        ConfirmPosition(_goal);
    }

    internal void RefreshPlayerAppearance()
    {
        _bar.ApplyAppearanceSettings();
        UpdateBackdrop();
    }

    private static readonly Brush GameDark = GameSurface(Color.FromArgb(194, 23, 27, 34), Color.FromArgb(154, 13, 17, 23));
    private static readonly Brush GamePale = GameSurface(Color.FromArgb(224, 247, 247, 245), Color.FromArgb(188, 245, 246, 248));

    private static Brush GameSurface(Color leading, Color trailing)
    {
        var surface = new LinearGradientBrush(leading, trailing, 0);
        surface.Freeze();
        return surface;
    }

    private void UpdateBackdrop()
    {
        bool light = _bar.SongTitle.Foreground is SolidColorBrush ink &&
            ink.Color.R*.2126+ink.Color.G*.7152+ink.Color.B*.0722 < 128;
        bool quiet = Compact && SettingsManager.Current.TaskbarExperience.GameModeEnabled && !SystemParameters.HighContrast;
        // Soften only the material. Keep artwork, text and glyphs at full opacity.
        double strength = quiet ? .28 : 1;
        if (_bar.CapsuleShellHost.Opacity != strength) _bar.CapsuleShellHost.Opacity = strength;
        _back.Background = quiet ? (light ? GamePale : GameDark) : (light ? Pale : Dark);
        if (_standby != null) _standby.Foreground = light ? Brushes.Black : Brushes.White;
    }

    private void Place(Pixel point, Rect? screen = null)
    {
        _goal = GameCapsuleGesture.Constrain(point,screen ?? _screen.monitorArea,
            (int)Math.Ceiling(ActualWidth*_dpi),(int)Math.Ceiling(ActualHeight*_dpi),_dpi);
        MoveTo(_goal);
        ConfirmPosition(_goal);
    }

    // Avoid waiting for the render thread in WM_WINDOWPOSCHANGING on every drag sample.
    // Retain position reports and the existing topmost order.
    private void MoveTo(Pixel point) => PositionWindow(point, NativeMethods.SWP_NOSENDCHANGING);

    private bool _positioning;
    private Pixel? _nextPosition;
    private (Pixel Cursor, double X, double Y)? _dragGrip;

    private void PositionWindow(Pixel point, uint extraFlags)
    {
        if (_positioning)
        {
            _nextPosition = point;
            return;
        }
        using var operation = new UiFreezeWatchdog.Operation("Capsule.Move");
        _positioning = true;
        try
        {
            if (NativeMethods.SetWindowPos(_handle, 0, point.X, point.Y, 0, 0,
                NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOSIZE |
                NativeMethods.SWP_NOZORDER | extraFlags))
                _position = point;
        }
        finally { _positioning = false; }
        var pending = _nextPosition;
        _nextPosition = null;
        if (_closed || _returning || _inFlight) return;
        if (pending is { } latest && latest != _position)
        {
            // Drain one newer sample after the native callback, never recursively.
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                if (!_closed && !_returning && !_inFlight && _position == point && _goal == latest)
                    MoveTo(latest);
            }));
        }
    }

    private static bool Held(int key) => (NativeMethods.GetAsyncKeyState(key)&0x8000)!=0;

    private void AcceptDrag(bool enable, bool playbackOnly = false)
    {
        if (_unlocked == enable && _playbackOnly == playbackOnly) return;
        // Only change hit testing. Keep WS_EX_NOACTIVATE so a click never activates the overlay.
        CancelTransportPress();
        EndFullscreenMove(false);
        StopDropChecks();
        if (!playbackOnly) HideVolumeReadout();
        _playbackOnly = playbackOnly;
        _bar.SetFullscreenTransport(playbackOnly);
        int style = NativeMethods.GetWindowLong(_handle,NativeMethods.GWL_EXSTYLE);
        NativeMethods.SetWindowLong(_handle,NativeMethods.GWL_EXSTYLE,enable || playbackOnly ?
            style & ~NativeMethods.WS_EX_TRANSPARENT : style | NativeMethods.WS_EX_TRANSPARENT);
        _unlocked = enable;
        if (!enable)
        {
            _bar.CancelProgressScrub(immediate: true);
            _preferences?.Close();
            _back.ToolTip = null;
        }
        Cursor = (enable || playbackOnly) && !PositionLocked ? Cursors.SizeAll : Cursors.Arrow;
    }

    internal void ApplyBackgroundPruneLevel(MemoryPruneLevel level)
    {
        _bar.ApplyBackgroundPruneLevel(level);
        if (level >= MemoryPruneLevel.DisplayOff) _pointerAvoidance.Restore();
    }

    internal bool CanSampleAudio => !_closed && !_returning && !_inFlight && IsVisible && Opacity > 0 &&
        (!(Automatic || _passive) || FullscreenMotionActive);

    internal bool CoveredBy(nint foreground) =>
        foreground != 0 && _handle != 0 && NativeMethods.GetWindowRect(foreground, out var bounds) &&
        FullscreenSuspensionPolicy.IsUncoveredTaskbar(new Rect(bounds.Left, bounds.Top,
            Math.Max(0, bounds.Right - bounds.Left), Math.Max(0, bounds.Bottom - bounds.Top)),
            _current.monitorArea) == false ||
        foreground != 0 && _handle != 0 && TaskbarWindow.IsExclusiveFullscreenReported() &&
        MonitorUtil.GetMonitor(foreground).deviceId == _current.deviceId;

    internal bool IsGameOverlay(nint foreground)
    {
        if (foreground == 0 || foreground == _foreground || !Automatic ||
            !DisplayMonitorService.IsVisibleOnDesktop(_foreground) || NativeMethods.IsIconic(_foreground)) return false;
        return IsSystemGameOverlay(foreground);
    }

    internal static bool IsSystemGameOverlay(nint foreground)
    {
        if (foreground == 0) return false;
        NativeMethods.GetWindowThreadProcessId(foreground, out var pid);
        return TaskbarOccupiedAreaProbe.ReadProcessName(pid)?.ToUpperInvariant() is "GAMEBAR" or "GAMEBARFTSERVER" or "NVIDIA SHARE" or "NVIDIA OVERLAY";
    }

    internal void SetPassive(bool fullscreen, bool isGame = false)
    {
        if (_closed || Automatic || _returning) return;
        _gameForeground = fullscreen && isGame;
        _passive = fullscreen;
        if (fullscreen) Finish(false);
        SyncMotion();
        SyncFocus();
    }

    internal bool ShouldDismiss(nint foreground, long now) =>
        _foreground != foreground || !SettingsManager.Current.TaskbarExperience.OverlayEnabled ||
        !SettingsManager.Current.TaskbarBarEnabled || now >= _inactiveDeadline || NoticeExpired(now);

    private bool NoticeExpired(long now) => NoticeOnly && now >= _notice.HideAt;

    private void FadeGameSurface(double opacity, int milliseconds) =>
        GlassControlMotion.Animate(_back, OpacityProperty, opacity,
            TimeSpan.FromMilliseconds(milliseconds), milliseconds > 0 && Animate);

    internal bool Yielding => _yielding;

    internal void YieldToPointer(bool near, long now)
    {
        if (!Automatic || _closed) return;
        if (!CanYield) _pointerReturnAt = 0;
        else if (near) _pointerReturnAt = now + 260;
        bool hide = now < _pointerReturnAt;
        if (_yielding == hide) return;
        _yielding = hide;
        _bar.ApplyHostVisibilitySuspension(hide);
        SyncMotion();
        _bar.NotifyAudioPresentationChanged();
        if (!_noticeFading) FadeGameSurface(hide ? 0 : 1, Opacity == 0 || !CanYield ? 0 : hide ? 85 : 145);
    }

    private bool PointerNearSurface()
    {
        if (!NativeMethods.TryGetVisibleCursor(out var point)) return false;
        var pad = _dpi * 6;
        return point.X >= _position.X - pad && point.X < _position.X + ActualWidth * _dpi + pad &&
               point.Y >= _position.Y - pad && point.Y < _position.Y + ActualHeight * _dpi + pad;
    }

    private void Poll(object? sender,EventArgs e)
    {
        var active = Automatic ? NativeMethods.GetForegroundWindow() : 0;
        if (Automatic && NativeMethods.DesktopUnavailable(active))
        {
            if (_fullscreenDragOwner.HasValue) EndFullscreenMove(false);
            return;
        }
        long now = Environment.TickCount64;
        if (Automatic && ShouldDismiss(active, now) &&
            (!SettingsManager.Current.TaskbarExperience.OverlayEnabled ||
                !SettingsManager.Current.TaskbarBarEnabled || now >= _inactiveDeadline || NoticeExpired(now) || !IsGameOverlay(active)))
        {
            Close();
            return;
        }
        if (_dropChecks > 0)
        {
            CheckDroppedPosition(sender, e);
            if (_dropChecks <= 1) StopDropChecks();
            else _dropChecks--;
            if (!Automatic) return;
        }
        if (_fullscreenDragOwner.HasValue)
        {
            if (!CanContinueFullscreenMove()) EndFullscreenMove(false);
            else if (!Held(SystemParameters.SwapButtons ? 2 : 1)) EndFullscreenMove(true);
            else if (NativeMethods.GetCursorPos(out var cursor)) MoveFullscreen(new(cursor.X, cursor.Y));
            if (!Automatic || _closed) return;
        }
        if (Automatic)
        {
            if (NoticeOnly && !_noticeFading && now >= _notice.HideAt - FadeOutMs)
            {
                _noticeFading = true;
                if (!_yielding) FadeGameSurface(0, (int)(_notice.HideAt - now));
            }
            bool canYield = CanYield;
            if (canYield || _yielding) YieldToPointer(canYield && PointerNearSurface(), now);
            AcceptDrag(false, FullscreenInputAllowed);
            EndTitlePreview(now);
            return;
        }
        if (Held(0x1B) || !IsMouseCaptured) { Finish(false); return; }
        if (!Held(SystemParameters.SwapButtons ? 2 : 1))
        {
            if (_resizeEdge != 0) TrackResize();
            Finish(_moving);
            return;
        }
        TrackPointer();
    }

    internal void EndTitlePreview(long now)
    {
        if (_showTitleUntil == 0 || now < _showTitleUntil) return;
        _showTitleUntil = 0;
        _bar.SetGameText(Compact, _snapshot is { IsPlaying: false });
    }

    // Stay on the original screen. A game overlay never starts a desktop
    // pickup, resize, taskbar return, seek or switch to fullscreen lyrics.
    private void BeginFullscreenMove(Point point)
    {
        if (PositionLocked) return;
        var foreground = NativeMethods.GetForegroundWindow();
        if (!FullscreenInputAllowed ||
            (Automatic && foreground != _foreground) || !NativeMethods.GetWindowRect(_handle, out var bounds))
            return;
        var start = PointToScreen(point);
        StopDropChecks();
        // A non-activating overlay may be denied capture. The existing watch
        // still follows the physical pointer and observes release outside it.
        _ = CaptureMouse();
        StopMotion();
        _fullscreenDragOwner = foreground;
        _start = new((int)Math.Round(start.X), (int)Math.Round(start.Y));
        _origin = _position = _goal = new(bounds.Left, bounds.Top);
        _moving = false;
        _watch.Interval = TimeSpan.FromMilliseconds(28);
        _watch.Start();
    }

    private bool CanContinueFullscreenMove() => !_closed && _playbackOnly &&
        FullscreenInputAllowed &&
        !Held(0x1B) && NativeMethods.GetForegroundWindow() == _fullscreenDragOwner;

    private void MoveFullscreen(Pixel cursor)
    {
        if (!_moving && CapsuleCardGesture.WithinSlop(_start, cursor, _dpi)) return;
        _moving = true;
        _goal = GameCapsuleGesture.Constrain(new(_origin.X + cursor.X - _start.X, _origin.Y + cursor.Y - _start.Y),
            Automatic ? _screen.monitorArea : DesktopBounds,
            (int)Math.Ceiling(ActualWidth * _dpi), (int)Math.Ceiling(ActualHeight * _dpi), _dpi);
        MoveAtGrip();
    }

    private void EndFullscreenMove(bool commit)
    {
        if (!_fullscreenDragOwner.HasValue) return;
        StopGripChecks();
        _fullscreenDragOwner = null;
        if (IsMouseCaptured) ReleaseMouseCapture();
        if (_closed || !_moving)
        {
            StopDropChecks();
            return;
        }
        _moving = false;
        if (!commit) _goal = _origin;
        if (_position != _goal) MoveTo(_goal);
        // A stale layered frame can arrive between timer ticks. Check at the next
        // paint too. The existing drag clock ends this even when rendering pauses.
        if (_dropChecks == 0) CompositionTarget.Rendering += CheckDroppedPosition;
        _dropChecks = 14;
        _watch.Interval = TimeSpan.FromMilliseconds(16);

        if (commit && !Automatic && _position == _goal && _position != _origin) SaveDesktop(_position);
        if (commit && Automatic && _position == _goal && _position != _origin)
        {
            var current = SettingsManager.Current.TaskbarExperience;
            var saved = GameCapsuleGesture.Remember(_position, _screen.monitorArea,
                (int)Math.Ceiling(ActualWidth * _dpi), (int)Math.Ceiling(ActualHeight * _dpi), _dpi, current.OverlayPosition);
            SettingsManager.SetTaskbarExperienceSettings(current.WithOverlayPosition(saved));
        }
    }

    private void CheckDroppedPosition(object? sender, EventArgs e)
    {
        if (_dropChecks > 0 && _position == _goal) CorrectStaleOrigin();
    }

    private int _gripFrames;
    private DispatcherOperation? _gripCheck;
    private bool HasGrip => !_closed && !_landing && !_returning && !_inFlight &&
        ((_dragGrip.HasValue && _holding) || (_fullscreenDragOwner.HasValue && _moving));

    private void MoveAtGrip(bool reveal = false)
    {
        if (_position != _goal)
        {
            MoveTo(_goal);
            if (!HasGrip) return;
            // A layered frame queued before this move can still restore its old
            // origin. Recheck after painting without a synchronous render flush.
            if (_gripFrames == 0) CompositionTarget.Rendering += GripFrame;
            _gripFrames = 2;
        }
        if (reveal && _holding && Opacity == 0) Opacity = 1;
        CheckHeldPosition();
    }

    private void GripFrame(object? sender, EventArgs e)
    {
        if (_gripFrames == 0) return;
        if (--_gripFrames == 0) CompositionTarget.Rendering -= GripFrame;
        _gripCheck ??= Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            _gripCheck = null;
            CheckHeldPosition();
        }));
    }

    private void StopGripChecks()
    {
        if (_gripFrames != 0) CompositionTarget.Rendering -= GripFrame;
        _gripFrames = 0;
        _gripCheck?.Abort();
        _gripCheck = null;
    }

    internal void CheckHeldPosition()
    {
        if (HasGrip) CorrectStaleOrigin();
    }

    private void CorrectStaleOrigin()
    {
        if (!_closed && !_positioning && NativeMethods.GetWindowRect(_handle, out var bounds) &&
            (bounds.Left != _goal.X || bounds.Top != _goal.Y))
            MoveTo(_goal);
    }

    private void StopDropChecks()
    {
        if (_dropChecks != 0) CompositionTarget.Rendering -= CheckDroppedPosition;
        _dropChecks = 0;
        if (Automatic) _watch.Interval = TimeSpan.FromMilliseconds(80);
        else _watch.Stop();
    }

    private void Pressure(double scale)
    {
        var animation = DisplayRefreshRatePolicy.AtCurrentRate(new DoubleAnimation(scale,TimeSpan.FromMilliseconds(
            MotionPolicy.ResolveCurrent().UseDecorativeEffects && !SystemParameters.HighContrast ? 150 : 0))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        _press.BeginAnimation(ScaleTransform.ScaleXProperty,animation);
        _press.BeginAnimation(ScaleTransform.ScaleYProperty,animation);
    }

    // Route only deliberate taps to the existing transport commands. Suppress
    // normal hover expansion and never activate a player on a missed drag.
    private Button? ButtonAt(Point p)
    {
        bool Hit(Button b) => b.IsVisible &&
            new Rect(b.RenderSize).Contains(TranslatePoint(p,b));
        if (Hit(_bar.TaskbarFavoriteButton)) return _bar.TaskbarFavoriteButton;
        if (Hit(_bar.TaskbarRestPreviousButton)) return _bar.TaskbarRestPreviousButton;
        if (Hit(_bar.TaskbarRestPlayPauseButton)) return _bar.TaskbarRestPlayPauseButton;
        if (Hit(_bar.TaskbarRestNextButton)) return _bar.TaskbarRestNextButton;
        return null;
    }

    // The original control stays passive so its taskbar hover panel never opens here.
    // A button tap must not depend on window capture, cursor polling or the drag timer.
    private bool TransportAvailable => !_closed && !_awaitingTrack && !_inFlight && !_returning && !_landing &&
        _route == null && _resizeEdge == 0 && !_fullscreenDragOwner.HasValue &&
        (_playbackOnly || (_unlocked && _landed));

    // Handle only wheel messages delivered to this window. In particular, a hidden cursor
    // parked on the capsule during mouse-look must never adjust the player's volume.
    protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
    {
        base.OnPreviewMouseWheel(e);
        if (e.Handled || !_playbackOnly || !NativeMethods.TryGetVisibleCursor(out var cursor) ||
            !new Rect(_back.RenderSize).Contains(_back.PointFromScreen(new Point(cursor.X, cursor.Y)))) return;
        e.Handled = TryVolumeWheel(e.Delta, NativeMethods.GetForegroundWindow());
    }

    private bool CanAdjustFullscreenVolume => _playbackOnly && TransportAvailable && FullscreenInputAllowed &&
        !_yielding && _pressedButton == null && !_bar.IsUpdateOverlayActive && IsVisible && Opacity > 0 &&
        CanShowTrack(_snapshot, SettingsManager.Current.TaskbarExperience);

    private bool OwnsFullscreenInput(nint foreground) =>
        Automatic ? foreground == _foreground : _passive && CoveredBy(foreground);

    internal bool TryVolumeWheel(int delta, nint foreground)
    {
        if (delta == 0 || !CanAdjustFullscreenVolume || VolumeWheelRequested is not { } adjust ||
            !OwnsFullscreenInput(foreground) ||
            _media.CurrentSnapshot is not { IsConnected: true } active ||
            !string.Equals(active.SourceId, _snapshot!.SourceId, StringComparison.OrdinalIgnoreCase)) return false;

        return adjust(this, Math.Sign(delta) * WheelInput.GetStepCount(delta));
    }

    // A static, in-place readout also works while decorative motion is suspended.
    // Keep the transport visible and the capsule's geometry unchanged.
    internal void ShowVolumeReadout(int? percent)
    {
        if (!CanAdjustFullscreenVolume) return;
        var slot = _bar.SongInfoStackPanel;
        if (_volumeReadout == null)
        {
            _volumeReadout = new Viewbox
            {
                StretchDirection = System.Windows.Controls.StretchDirection.DownOnly,
                IsHitTestVisible = false,
                Child = new TextBlock { FontSize = 14, FontWeight = FontWeights.SemiBold }
            };
            slot.Children.Add(_volumeReadout);
        }
        var label = (TextBlock)_volumeReadout.Child;
        label.Foreground = _bar.SongTitle.Foreground;
        label.Text = percent is int value
            ? $"{Translations.Get("Quick.Volume")}  {value}%"
            : Translations.Get("Panel.FullPanel.VolumeUnavailable");
        _volumeReadout.Height = slot.Height;
        _volumeReadout.Visibility = Visibility.Visible;
        _bar.SongInfoSurface.Visibility = Visibility.Collapsed;
        _volumeHold.Stop();
        _volumeHold.Start();
    }

    private void EndVolumeReadout(object? sender, EventArgs e) => HideVolumeReadout();

    internal void HideVolumeReadout()
    {
        if (!_volumeHold.IsEnabled) return;
        _volumeHold.Stop();
        _volumeReadout!.Visibility = Visibility.Collapsed;
        _bar.SongInfoSurface.Visibility = Visibility.Visible;
    }

    private sealed class TransportSurface(GameCapsuleWindow owner) : Border
    {
        protected override HitTestResult? HitTestCore(PointHitTestParameters hit) =>
            owner.TransportAvailable && owner.ButtonAt(TranslatePoint(hit.HitPoint, owner)) is { IsEnabled: true }
                ? new PointHitTestResult(this, hit.HitPoint) : null;
    }

    private void CancelTransportPress()
    {
        _pressedButton = null;
        _atPress = null;
    }

    // A game can recenter its pointer before WPF activates the mouse input stream.
    // Use the delivered client points for this button pair only. Leave dragging,
    // volume, the update banner and all desktop input with their usual owners.
    private bool HandleFullscreenTransport(int message, nint wParam, nint lParam)
    {
        const int wmCancelMode = 0x001F, wmMouseMove = 0x0200, wmDoubleClick = 0x0203,
            wmCaptureChanged = 0x0215, wmMouseLeave = 0x02A3;
        bool down = message is NativeMethods.WM_LBUTTONDOWN or wmDoubleClick;
        if (!down && _pressedButton == null) return false;
        if (message is wmMouseLeave or wmCancelMode or wmCaptureChanged or NativeMethods.WM_RBUTTONDOWN ||
            (message is wmMouseMove or NativeMethods.WM_MOUSEWHEEL && (wParam & 1) == 0))
        {
            CancelTransportPress();
            return false;
        }
        if (!down && message is not (wmMouseMove or NativeMethods.WM_LBUTTONUP)) return false;
        if (down)
        {
            CancelTransportPress();
            if (_bar.IsUpdateOverlayActive) return false;
        }
        if (PresentationSource.FromVisual(this)?.CompositionTarget is not { } target) return false;
        var point = target.TransformFromDevice.Transform(new Point(unchecked((short)lParam), unchecked((short)(lParam >> 16))));
        if (down) return BeginTransportPress(point);
        if (message == NativeMethods.WM_LBUTTONUP) return ReleaseTransportPress(point, Held(0x1B));
        if (WithinTransportPress(point)) return true;
        CancelTransportPress();
        return false;
    }

    // Keep small pointer jitter inside this press. Releasing still requires an
    // exact hit, and entering a different button or leaving the window cancels.
    private bool WithinTransportPress(Point point)
    {
        if (_pressedButton is not { } pressed) return false;
        var hit = ButtonAt(point);
        if (!_playbackOnly || hit != null) return hit == pressed;
        var bounds = new Rect(pressed.RenderSize);
        bounds.Inflate(SystemParameters.MinimumHorizontalDragDistance, SystemParameters.MinimumVerticalDragDistance);
        return new Rect(RenderSize).Contains(point) && bounds.Contains(TranslatePoint(point, pressed));
    }

    private bool TryGetFullscreenPointer(out nint foreground)
    {
        var state = _readFullscreenPointer();
        foreground = state.Foreground;
        return state.CursorVisible && FullscreenInputAllowed && OwnsFullscreenInput(foreground);
    }

    internal bool BeginTransportPress(Point point)
    {
        CancelTransportPress();
        // Both native messages and routed WPF presses pass this check. Reject
        // stale fullscreen windows and hidden game pointers before drag fallback.
        if (_playbackOnly && !TryGetFullscreenPointer(out _pressedForeground)) return true;
        if (!TransportAvailable || ButtonAt(point) is not { } button) return false;
        _preferences?.Close();
        // A disabled control is still not a drag handle.
        if (!button.IsEnabled) return true;
        if (_playbackOnly) _pressedSourceVersion = _media.TransportSourceVersion;
        _pressedButton = button;
        _atPress = _snapshot;
        return true;
    }

    internal bool ReleaseTransportPress(Point point, bool cancelled)
    {
        if (_pressedButton is not { } pressed) return false;
        var song = _atPress;
        CancelTransportPress();
        if (cancelled || song == null || !TransportAvailable || !pressed.IsEnabled || pressed != ButtonAt(point) ||
            !SameTrack(song, _snapshot)) return true;
        if (!_playbackOnly)
        {
            pressed.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            return true;
        }

        // Never run a player command in the native message hook. Consume the press
        // before queuing so a routed mouse-up cannot send a second command.
        var sourceVersion = _pressedSourceVersion;
        var foreground = _pressedForeground;
        bool CanDispatch() => _playbackOnly && TransportAvailable &&
            !_yielding && IsVisible && Opacity > 0 && !_bar.IsUpdateOverlayActive &&
            pressed.IsEnabled && pressed.IsVisible && SameTrack(song, _snapshot) &&
            sourceVersion == _media.TransportSourceVersion && _media.CurrentSnapshot is { IsConnected: true } current &&
            (pressed != _bar.TaskbarRestPlayPauseButton ||
                song.IsPlaying == _snapshot!.IsPlaying && song.IsPlaying == current.IsPlaying && !current.IsPlaybackChanging) &&
            PlaybackIdentity.Matches(song, current) && TryGetFullscreenPointer(out var active) && foreground == active;
        if (CanDispatch())
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                if (CanDispatch()) pressed.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }));
        return true;
    }

    private static bool SameTrack(MediaSnapshot? song, MediaSnapshot? current) =>
        song is { IsConnected: true } && current is { IsConnected: true } &&
        PlaybackIdentity.From(song) == PlaybackIdentity.From(current);

    private sealed class ProgressSurface(GameCapsuleWindow owner) : Border
    {
        protected override HitTestResult? HitTestCore(PointHitTestParameters hit)
        {
            var rail = owner._bar.TaskbarRestProgressHitRail;
            if (!owner._unlocked || !owner._landed || owner._playbackOnly || owner._inFlight ||
                owner._returning || owner._closed || owner._route != null || owner._resizeEdge != 0 ||
                !rail.IsVisible || !new Rect(rail.RenderSize).Contains(TranslatePoint(hit.HitPoint, rail)))
                return null;
            var point = TranslatePoint(hit.HitPoint, owner);
            return owner.ResizeEdge(point) == 0 && owner.ButtonAt(point) == null
                ? new PointHitTestResult(this, hit.HitPoint) : null;
        }
    }

    // Avoid display enumeration for motion within the current monitor.
    private void ScreenFor(Pixel cursor)
    {
        var area = _current.monitorArea;
        if (cursor.X < area.Left || cursor.X >= area.Right || cursor.Y < area.Top || cursor.Y >= area.Bottom)
            _current = MonitorUtil.GetMonitorAt(new() { X=cursor.X,Y=cursor.Y });
        // The cursor can be on the next monitor while the HWND still uses
        // the original DPI. Use the actual window scale for the grip.
        _dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
    }

    private Pixel GripOrigin(Pixel cursor, double x, double y)
    {
        var bounds = GameCapsuleGesture.DragBounds(_current.monitorArea,_screens,cursor.Y-y*_dpi,ActualHeight*_dpi);
        return GameCapsuleGesture.Constrain(new(cursor.X-(int)(x*_dpi), cursor.Y-(int)(y*_dpi)),
            bounds,(int)Math.Ceiling(ActualWidth*_dpi),(int)Math.Ceiling(ActualHeight*_dpi),_dpi);
    }

    internal void Follow(Pixel cursor, double anchor, string? hint)
    {
        if (_closed) return;
        ScreenFor(cursor);
        _dragGrip = (cursor, ActualWidth * anchor, ActualHeight * .5);
        _goal = GripOrigin(cursor, ActualWidth * anchor, ActualHeight * .5);
        Cue(hint);
        // Only the artwork has inertia. Keep the native grip on this sample from the first frame.
        MoveAtGrip(reveal: true);
    }

    internal void Land(MonitorUtil.MonitorInfo? destination)
    {
        if (_closed) return;
        StopGripChecks();
        // The record can still be folding at release. Finish it before taking the flight frame.
        if (_animating && !_gliding)
        {
            _pendingFlight = destination;
            _landing = true;
            AcceptDrag(false);
            return;
        }
        _landing = false;
        _landed = true;
        SetPassive(_passive, _gameForeground);
        if (destination is not { } target || FocusFlightTransitionWindow.IsFlightActive) { DropOnDesktop(); return; }
        var connected = MonitorUtil.GetMonitors().FirstOrDefault(m =>
            m.deviceId == target.deviceId && m.monitorArea == target.monitorArea);
        if (connected.monitorArea.Width <= 0) { DropOnDesktop(); return; }
        _dragGrip = null;
        _inFlight = true;
        AcceptDrag(false);
        // Land may be called from mouse capture or CompositionTarget.Rendering.
        // Finish that callback before snapshotting, moving windows or activating Focus.
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => StartFocusFlight(connected)));
    }

    private void StartFocusFlight(MonitorUtil.MonitorInfo connected)
    {
        if (_closed || !_inFlight || _returning) return;
        using var operation = new UiFreezeWatchdog.Operation("Capsule.StartFocus");
        ForgetDesktopSession();
        if (FocusLyricsWindow.TryActivateExisting(connected,enterFullscreen:true))
        {
            Close();
            return;
        }
        var palette = PanelArtworkPalettePolicy.Resolve(_snapshot?.Artwork);
        var field = PanelColorFieldPolicy.ResolveCardStage(_snapshot?.Artwork,palette.Accent,palette.Highlight,
            SettingsManager.Current.FullPanelPresentation.VisualTheme,SystemParameters.HighContrast);
        var source = _tile ?? _back;
        if (_tile != null) _tile.UpdateLayout();
        FocusFlightTransitionWindow.FlyFromElement(this,source,_media,field,startCornerRadius:source.CornerRadius.TopLeft,
            explicitTargetMonitor:connected,onFlightStarted:HideForFlight,onFlightCompleted:EndFlight);
        if (_inFlight && !FocusFlightTransitionWindow.IsFlightActive) EndFlight();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        var point = e.GetPosition(this);
        _overlayPress = _bar.IsUpdateOverlayActive && (_unlocked || _playbackOnly);
        if (_overlayPress) { e.Handled = true; return; }
        if (BeginTransportPress(point))
        {
            e.Handled = true;
            return;
        }
        if (_playbackOnly && TransportAvailable)
        {
            e.Handled = true;
            BeginFullscreenMove(point);
            return;
        }
        if (!_unlocked || _closed || _resizeEdge != 0 || _route != null) return;
        _preferences?.Close();
        int edge = ResizeEdge(point);
        // Dock before taking capture. Interactive targets keep their own gestures.
        if (GameCapsuleGesture.ShouldDock(e.ClickCount, edge, ButtonAt(point) != null))
        {
            e.Handled = true;
            ReturnToDock();
            return;
        }

        if (PositionLocked) { e.Handled = true; return; }
        if (!NativeMethods.GetCursorPos(out var p) || !CaptureMouse()) return;
        e.Handled = true;
        StopMotion();
        _origin = _position;
        _start = _last = new(p.X,p.Y);
        _anchorX = (_start.X-_origin.X)/_dpi;
        _anchorY = (_start.Y-_origin.Y)/_dpi;
        _moving = false;
        if (edge != 0)
        {
            BeginResize(edge, e.ClickCount == 2);
            return;
        }
        _screens = MonitorUtil.GetMonitors();
        _route = new(_start,_screens) { FromCapsule = true };
        _route.Sample(_start,Environment.TickCount64);
        _watch.Interval = TimeSpan.FromMilliseconds(28);
        _watch.Start();
        Press();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_pressedButton != null && !WithinTransportPress(e.GetPosition(this)))
            CancelTransportPress();
        if (_playbackOnly)
        {
            if (_fullscreenDragOwner.HasValue && !_positioning)
            {
                if (NativeMethods.GetCursorPos(out var cursor))
                    MoveFullscreen(new(cursor.X, cursor.Y));
                else
                {
                    var point = PointToScreen(e.GetPosition(this));
                    MoveFullscreen(new((int)Math.Round(point.X), (int)Math.Round(point.Y)));
                }
            }
            return;
        }
        if (_resizeEdge != 0) return; // Coalesce layout work on the capture timer.
        if (_route != null && IsMouseCaptured) TrackPointer();
        else if (_unlocked) ShowResizeCursor(ResizeEdge(e.GetPosition(this)) != 0);
    }

    private void TrackPointer()
    {
        if (_resizeEdge != 0) { TrackResize(); return; }
        if (_route == null || !NativeMethods.GetCursorPos(out var p)) { Finish(false); return; }
        Pixel cursor = new(p.X,p.Y);
        if (!_moving && CapsuleCardGesture.WithinSlop(_start,cursor,_dpi)) return;
        _moving = true;
        _route.Sample(cursor,Environment.TickCount64);
        if (_last != cursor)
        {
            ScreenFor(cursor);
            _dragGrip = (cursor,_anchorX,_anchorY);
            _goal = GripOrigin(cursor,_anchorX,_anchorY);
            _last = cursor;
        }
        MoveAtGrip();
        Cue(TaskbarWindow.IsCardReturnTarget(cursor) ? "FloatingCapsule.Return" :
            _route.Target != null ? _route.Hint : null);
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        CancelTransportPress();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (_overlayPress)
        {
            _overlayPress = false;
            e.Handled = true;
            if (IsMouseOver && !_closed && (_unlocked || _playbackOnly)) _bar.RestoreUpdateOverlay();
            return;
        }
        if (_fullscreenDragOwner.HasValue)
        {
            e.Handled = true;
            EndFullscreenMove(CanContinueFullscreenMove());
            return;
        }
        if (_pressedButton != null)
        {
            e.Handled = ReleaseTransportPress(e.GetPosition(this), Held(0x1B));
            return;
        }
        if (_route == null && _resizeEdge == 0) return;
        e.Handled = true;
        if (_resizeEdge != 0) { TrackResize(); Finish(!Held(0x1B)); return; }
        TrackPointer();
        Finish(!Held(0x1B) && _route != null);
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        CancelTransportPress();
        if (!_unlocked || _closed) return;
        e.Handled = true;
        if (_route != null || _resizeEdge != 0) Finish(false);
        else if (_preferences != null) _preferences.Close();
        else if (TaskbarWindow.OpensSettingsDirectly(false, Keyboard.Modifiers, SettingsManager.Current.Interaction.UseMenuOnShiftRightClick))
            OpenSettings?.Invoke();
        else ShowCapsuleSettings();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        CancelTransportPress();
        EndFullscreenMove(false);
        Finish(false);
    }

    private void Finish(bool commit)
    {
        if (_resizeEdge != 0) { FinishResize(commit); return; }
        if (_route == null) return;
        StopGripChecks();
        var target = _route.Target;
        _route = null;
        _watch.Stop();
        if (IsMouseCaptured) ReleaseMouseCapture();
        if (_closed) return;
        if (!commit || !_moving)
        {
            _dragGrip = null;
            Settle();
            if (_moving) GlideBack(_origin,false);
        }
        else if (TaskbarWindow.IsCardReturnTarget(_last)) ReturnToDock();
        else Land(target);
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        HideVolumeReadout();
        _volumeHold.Tick -= EndVolumeReadout;
        VolumeWheelRequested = null;
        AFMediaBar.Resources.Translations.LanguageChanged -= RefreshResizeTooltip;
        _manualGap.Stop();
        StopGripChecks();
        _pointerAvoidance.Restore();
        CancelTransportPress();
        EndFullscreenMove(false);
        StopDropChecks();
        // A cancelled press can retire the control before it has a native handle.
        if (_handle != IntPtr.Zero && HwndSource.FromHwnd(_handle) is { } source)
        {
            source.RemoveHook(CapsuleWindowProc);
            source.DpiChanged -= WindowHelper.OnPassiveWindowDpiChanged;
        }
        StopMotion();
        EndCarry();
        FocusLyricsWindow.PresentationChanged -= SyncFocus;
        _bar.CancelProgressScrub(immediate: true);
        _bar.EndLift(false);
        _bar.ReleaseCapsuleResources();
        _bar.RequestPlaybackAsync = null;
        _watch.Stop();
        _watch.Tick -= Poll;
        Finish(false);
        base.OnClosed(e);
    }
}
