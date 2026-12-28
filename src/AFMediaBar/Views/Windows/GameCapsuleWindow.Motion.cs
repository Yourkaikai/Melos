using System.Diagnostics;
using System.Windows.Threading;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Settings;
using System.Windows.Media;
using System.Windows.Media.Animation;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Layout;
using AFMediaBar.Classes.Utils;
using AFMediaBar.Components;
using AFMediaBar.Resources;
using Pixel = System.Drawing.Point;

namespace AFMediaBar.Views.Windows;

internal sealed partial class GameCapsuleWindow
{
    internal Func<Point?>? DockPoint { get; set; }
    private Pixel _from, _goal;
    private IReadOnlyList<MonitorUtil.MonitorInfo> _screens = [];
    private long _motionStart;
    private bool _animating, _gliding, _returning, _holding;
    private bool _landed, _passive, _inFlight;
    private MonitorUtil.MonitorInfo? _pendingFlight;
    private bool _landing;
    private FrameworkElement? _cueSlot;

    private static bool Animate => !SystemParameters.HighContrast && MotionPolicy.ResolveCurrent().UseDecorativeEffects;

    private void Press()
    {
        var grip = Math.Clamp(_anchorX/Math.Max(1,ActualWidth),0,1);
        _back.RenderTransformOrigin = new(grip,.5);
        _bar.PressToLift(_press,grip);
        _holding = true;
    }

    internal void LiftFrom(TaskBarMediaControl source,double anchor,IReadOnlyList<MonitorUtil.MonitorInfo>? screens)
    {
        _screens = screens ?? [];
        var hand = source.PointToScreen(new Point(source.ActualWidth*anchor,source.ActualHeight*.5));
        _from = new((int)Math.Round(hand.X-ActualWidth*_dpi*anchor),(int)Math.Round(hand.Y-ActualHeight*_dpi*.5));
        _back.RenderTransformOrigin = new(anchor,.5);
        _press.ScaleX = _press.ScaleY = (source.RenderTransform as ScaleTransform)?.ScaleX ?? 1;
        _bar.SongImageSpin.Angle = source.AlbumAngle;
        _bar.PressToLift(_press,anchor,true);
        _holding = true;
        // Follow positions the transparent window before revealing its first frame.
        if (Animate)
        {
            BeginCarry(anchor, source.ActualWidth);
            StartMotion(false);
        }
    }

    internal void Park()
    {
        StopGripChecks();
        if (Opacity == 0) return;
        StopMotion();
        _dragGrip = null;
        EndCarry();
        Cue(null);
        Opacity = 0;
        _bar.EndLift(false);
        _press.BeginAnimation(ScaleTransform.ScaleXProperty,null);
        _press.BeginAnimation(ScaleTransform.ScaleYProperty,null);
        _holding = false;
    }

    private void DropOnDesktop()
    {
        EndCarry();
        Settle();
        if (_dragGrip != null && _current.dpiX > 0 && _current.dpiX != Math.Round(96 * _dpi))
        {
            // A pickup may finish inside Rendering. Let the move and that frame unwind.
            _landing = true;
            AcceptDrag(false);
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(CompleteDesktopDrop));
            return;
        }
        _dragGrip = null;
        ApplyWidth(_preferredWidth);
        var point = _animating ? _goal : _position;
        var fit = GameCapsuleGesture.SnapDesktop(point, DesktopBounds, DesktopWidth, DesktopHeight, _dpi);
        SaveDesktop(fit);
        if (point != fit) GlideBack(fit,false);
        else ConfirmPosition(fit);
        SyncFocus();
    }

    private void CompleteDesktopDrop()
    {
        if (_closed || _returning || _inFlight || !_landing || _dragGrip is not { } grip) return;
        _landing = false;
        _dragGrip = null;
        using var operation = new UiFreezeWatchdog.Operation("Capsule.DropDpi");
        // A held window may have crossed back and forth. Use the final monitor, never
        // a cached WM_DPICHANGED pointer or the suggested origin from a previous frame.
        ApplyDesktopDrop(grip, MonitorUtil.GetMonitorAt(new() { X = grip.Cursor.X, Y = grip.Cursor.Y }));
    }

    internal void ApplyDesktopDrop((Pixel Cursor, double X, double Y) grip, MonitorUtil.MonitorInfo destination)
    {
        _current = destination;
        Pixel AtGrip(double scale) => new(grip.Cursor.X - (int)(grip.X * scale),
            grip.Cursor.Y - (int)(grip.Y * scale));

        var dpi = _current.dpiX;
        if (dpi > 0 && dpi != Math.Round(96 * VisualTreeHelper.GetDpi(this).DpiScaleX))
        {
            // The source screen may have narrowed the capsule. Suggest the destination width
            // immediately so WPF does not paint one frame at the old right edge.
            var scale = Math.Max(1, dpi / 96d);
            var width = (int)Math.Ceiling(GameCapsuleGesture.FitWidth(_preferredWidth, DesktopBounds, scale) * scale);
            var height = (int)Math.Ceiling(ActualHeight * scale);
            var point = GameCapsuleGesture.Constrain(AtGrip(scale), DesktopBounds, width, height, scale);
            var rect = new NativeMethods.RECT { Left = point.X, Top = point.Y,
                Right = point.X + width, Bottom = point.Y + height };
            NativeMethods.SendWindowDpiChange(_handle, NativeMethods.WM_DPICHANGED, (nint)(dpi | dpi << 16), ref rect);
            if (_closed) return;
        }
        _dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        ApplyWidth(_preferredWidth);
        // Constrain the measured size at the actual DPI, preserving the original grab point.
        Place(GameCapsuleGesture.SnapDesktop(AtGrip(_dpi), DesktopBounds, DesktopWidth, DesktopHeight, _dpi), DesktopBounds);
        _goal = _position;
        SaveDesktop(_position);
        ConfirmPosition(_position);
        SyncFocus();
    }

    // A previously queued layered frame can leave the HWND at its old origin.
    // Handoff may need one full WPF notification. During a drag only use lightweight moves.
    private void ConfirmPosition(Pixel expected)
    {
        // Let the current frame finish first. A newer gesture always owns the window.
        // Only a visible mismatch needs a full WPF position notification.
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (_closed || _returning || _inFlight || _position != expected) return;
            if (NativeMethods.GetWindowRect(_handle, out var bounds) &&
                (bounds.Left != expected.X || bounds.Top != expected.Y))
                PositionWindow(expected, 0);
        }));
    }

    private void Settle()
    {
        Cue(null);
        if (!_holding) return;
        _holding = false;
        _bar.EndLift(true);
        Pressure(1);
    }

    internal void ReturnToDock()
    {
        if (_closed || _returning) return;
        ForgetDesktopSession();
        StopGripChecks();
        _dragGrip = null;
        EndCarry();
        if (Opacity == 0 || !Animate || DockPoint?.Invoke() is not { } dock) { Close(); return; }
        AcceptDrag(false);
        Cue(null);
        Pressure(.94);
        GlideBack(new((int)(dock.X-ActualWidth*_dpi/2),(int)(dock.Y-ActualHeight*_dpi/2)),true);
    }

    private void GlideBack(Pixel point,bool close)
    {
        StopMotion();
        if (!close) ScreenFor(point);
        _from = _position;
        _goal = point;
        _returning = close;
        if (Animate) StartMotion(true);
        else if (close) Close();
        else MoveTo(point);
    }

    private void StartMotion(bool glide)
    {
        _gliding = glide;
        _motionStart = Stopwatch.GetTimestamp();
        if (_animating) return;
        _animating = true;
        _nextMotionFrameTick = 0;
        CompositionTarget.Rendering += MotionFrame;
    }

    private void StopMotion()
    {
        if (!_animating) return;
        _animating = false;
        CompositionTarget.Rendering -= MotionFrame;
    }

    private void MoveAlongStroke(double t)
    {
        int Mix(int a,int b) => (int)Math.Round(a+(b-a)*t);
        Pixel next = new(Mix(_from.X,_goal.X),Mix(_from.Y,_goal.Y));
        if (next != _position) MoveTo(next);
    }

    private long _nextMotionFrameTick;

    private void MotionFrame(object? sender,EventArgs e)
    {
        if (!_animating || _closed) return;
        if (!AFMediaBar.Classes.Services.DisplayRefreshRatePolicy.AcceptAnimationFrame(ref _nextMotionFrameTick, Stopwatch.GetTimestamp())) return;
        double elapsed = Stopwatch.GetElapsedTime(_motionStart).TotalMilliseconds;
        double t = _gliding ? CapsuleFlight.Dock(elapsed) : CapsuleFlight.Pickup(elapsed);
        if (_gliding) MoveAlongStroke(t);
        if (_returning) Opacity = Math.Min(1,(1-t)*2);
        if (!_gliding && !AdvanceCarry(elapsed)) return;
        if (t < 1) return;
        if (!_returning) { ConfirmPosition(_goal); SyncFocus(); }
        StopMotion();
        if (_returning) Close();
        else if (_landing)
        {
            var target = _pendingFlight;
            _pendingFlight = null;
            Land(target);
        }
    }

    // Keep the cover and title legible while a direction temporarily takes
    // over the transport slot. Compact layouts can omit transport altogether.
    private void Cue(string? hint)
    {
        if (_lastCue == hint) return;
        _lastCue = hint;
        bool motion = Animate;
        void Fade(UIElement element,double value,int ms)
        {
            double from = element.Opacity;
            element.BeginAnimation(OpacityProperty,null);
            element.Opacity = value;
            if (motion) element.BeginAnimation(OpacityProperty,DisplayRefreshRatePolicy.AtCurrentRate(new DoubleAnimation(from,value,
                TimeSpan.FromMilliseconds(ms)) { FillBehavior = FillBehavior.Stop }));
        }
        if (hint == null)
        {
            if (_cueSlot != null) Fade(_cueSlot,1,115);
            _cueSlot = null;
            Fade(_cue,0,68);
            return;
        }

        // Never replace the current lyric. Use the transport or spectrum slot, then the
        // empty end padding of a text-only layout, keeping the same window and grip.
        FrameworkElement? slot = _bar.TaskbarMediaControlsSurface is { IsVisible: true, ActualWidth: >= 16 }
            ? _bar.TaskbarMediaControlsSurface
            : _bar.TaskbarSpectrumHoverSurface is { IsVisible: true, ActualWidth: >= 12 }
                ? _bar.TaskbarSpectrumHoverSurface : null;
        if (_cueSlot != slot)
        {
            if (_cueSlot != null) Fade(_cueSlot,1,90);
            _cueSlot = slot;
            if (slot != null) Fade(slot,0,62);
        }
        (string key,string arrow,int dx,int dy) = hint switch
        {
            "Turntable.Left" => ("Left","←",-1,0),
            "Turntable.Right" => ("Right","→",1,0),
            "Turntable.Here" => ("Top","↑",0,-1),
            _ => ("Dock","↓",0,1)
        };
        double width, x;
        if (slot != null)
        {
            width = Math.Min(slot.ActualWidth,86);
            x = slot.TranslatePoint(new(slot.ActualWidth/2,slot.ActualHeight/2),_face).X-width/2;
        }
        else
        {
            var text = _bar.SongInfoStackPanel;
            var textEnd = text.TranslatePoint(new(text.ActualWidth,0),_face).X;
            var artwork = _bar.SongImageBorder;
            if (artwork.IsVisible)
                textEnd = Math.Max(textEnd, artwork.TranslatePoint(new(artwork.ActualWidth,0),_face).X);
            width = Math.Clamp(_face.ActualWidth - textEnd - 2, 0, 18);
            x = _face.ActualWidth - width - 2;
            if (width < 10)
            {
                // No free end padding (e.g. the cover is last). Keep the artwork visible.
                if (_bar.SongImageBorder is not { IsVisible: true, ActualWidth: >= 14 } cover)
                {
                    Fade(_cue,0,68);
                    return;
                }
                _cueSlot = cover;
                Fade(cover,.22,62);
                width = cover.ActualWidth;
                x = cover.TranslatePoint(new(0,0),_face).X;
            }
        }
        _cue.Width = width;
        _cue.Foreground = _back.Background == Dark ? Brushes.White : Brushes.Black;
        _cue.Text = width < 64 ? arrow : Translations.Get("FloatingCapsule."+key);
        var offset = new TranslateTransform(x,0);
        _cue.RenderTransform = offset;
        if (_cue.Visibility != Visibility.Visible) _cue.Opacity = 0;
        _cue.Visibility = Visibility.Visible;
        Fade(_cue,1,115);
        if (!motion) return;
        double end = dx == 0 ? 0 : x;
        offset.BeginAnimation(dx == 0 ? TranslateTransform.YProperty : TranslateTransform.XProperty,
            DisplayRefreshRatePolicy.AtCurrentRate(new DoubleAnimation(end-(dx+dy)*5,end,TimeSpan.FromMilliseconds(148))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop }));
    }

    private void HideForFlight()
    {
        if (!_closed) Opacity = 0;
    }

    private void EndFlight()
    {
        if (_closed) return;
        // The overlay owns the handoff. Focus may have already been closed
        // by Escape before the curtain finishes fading. Never resurrect its source.
        Close();
    }

    internal void SyncFocus()
    {
        if (!_landed || _closed || _returning || _inFlight || _landing) return;
        var options = SettingsManager.Current.TaskbarExperience;
        bool covered = FocusLyricsWindow.FullscreenOn(MonitorUtil.GetMonitor(_handle)) != 0 ||
            _passive && (_awaitingTrack || !EligibleForOverlay || !CanShowTrack(_snapshot, options));
        if (_pointerAvoidance.IsHidden)
        {
            if (!covered && !_passive) return;
            _pointerAvoidance.Restore();
        }
        _bar.ApplyHostVisibilitySuspension(covered);
        AcceptDrag(!_passive && !covered, _passive && !covered && FullscreenInputAllowed);
        if (Topmost == covered) Topmost = !covered;
        if (covered || Opacity < 1)
        {
            _back.BeginAnimation(OpacityProperty,null);
            if (!covered && Animate)
                _back.BeginAnimation(OpacityProperty,DisplayRefreshRatePolicy.AtCurrentRate(new DoubleAnimation(0,_back.Opacity,TimeSpan.FromMilliseconds(153))
                    { FillBehavior = FillBehavior.Stop }));
            Opacity = covered ? 0 : 1;
            _bar.NotifyAudioPresentationChanged();
        }
    }
}
