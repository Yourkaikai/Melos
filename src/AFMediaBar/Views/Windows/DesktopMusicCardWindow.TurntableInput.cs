using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Layout;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Utils;
using AFMediaBar.Resources;
using Pixel = System.Drawing.Point;
using Arm = AFMediaBar.Classes.Services.Layout.TurntableArm;

namespace AFMediaBar.Views.Windows;

public partial class DesktopMusicCardWindow
{
    private bool _underFocus;

    // Keep the user's pin preference. A pinned card on the other screen stays put.
    private void SyncFocusLayer()
    {
        if (_isClosing || !IsVisible || IsCardPullActive) return;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        var focus = FocusLyricsWindow.FullscreenOn(MonitorUtil.GetMonitor(hwnd));
        if (focus == IntPtr.Zero)
        {
            if (_underFocus) Topmost = _isAutoSecondarySession || SettingsManager.Current.DesktopCard.Topmost;
            _underFocus = false;
            return;
        }
        // A child zoom window inherits the topmost group even if the owner moves down.
        CloseTurntableZoom();
        if (Topmost)
        {
            _underFocus = true;
            Topmost = false;
        }
        NativeMethods.SetWindowPosAfter(hwnd,focus,0,0,0,0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
    }

    internal void CompleteFocusPull(MonitorUtil.MonitorInfo screen)
    {
        if (_pull is null) return;
        StopAlbumLift();
        _deck?.FinishPull(false);
        CardRoot.Opacity = 1;
        CardScale.ScaleX = CardScale.ScaleY = 1;
        CardDeck.UpdateLayout();
        LaunchFromDeck(screen, () => EndCardPull(false));
    }

    private void LaunchFromDeck(MonitorUtil.MonitorInfo screen, Action restore)
    {
        bool done = false;
        void RestoreOnce()
        {
            if (done) return;
            done = true;
            restore();
            SyncFocusLayer();
        }
        try
        {
            if (_isClosing || FocusFlightTransitionWindow.IsFlightActive) return;
            // Resolve again at commit. A display can be disconnected mid-drag.
            var target = MonitorUtil.GetMonitors().FirstOrDefault(m => m.deviceId == screen.deviceId &&
                m.monitorArea == screen.monitorArea);
            if (target.monitorArea.Width <= 0) return;
            if (FocusLyricsWindow.TryActivateExisting(target, enterFullscreen:true)) return;
            FocusFlightTransitionWindow.FlyFromElement(this, CardDeck, _mediaSessionService, _activeColorField,
                startCornerRadius:_activeSpec.CornerRadius, onFlightStarted:RestoreOnce, onFlightCompleted:RestoreOnce,
                explicitTargetMonitor:target);
        }
        finally
        {
            // Guard paths (reduced motion, existing Focus, failed snapshot)
            // may open the real Focus window synchronously without an overlay.
            if (!FocusFlightTransitionWindow.IsFlightActive || _isClosing) RestoreOnce();
        }
    }

    private sealed partial class DeckFace
    {
        private enum Part { None, Body, Cover, Rail, Pin, Arm, Record, Previous, Next, Speed, Volume, Style, Top, Close }
        private Part _hit, _hover;
        private bool _showHeader;

        private void Hover(Part target)
        {
            if (_hover == target) return;
            _hover = target;
            ToolTip = target switch
            {
                Part.Top => Translations.Get(_card.Topmost ? "DesktopCard.Unpin" : "DesktopCard.Pin"),
                Part.Style => Translations.Get("DesktopCard.Style.ButtonTooltip"),
                Part.Close => Translations.Get("Common.Close"),
                Part.Pin => Translations.Get("Turntable.Detail"),
                Part.Cover => Translations.Get("Sleeve.Cover"),
                Part.Rail => Translations.Get("Sleeve.Rail"),
                Part.Record when !_near => Translations.Get("Sleeve.Rim"),
                Part.Previous => Translations.Get("Turntable.Previous"),
                Part.Next => Translations.Get("Turntable.Next"),
                Part.Record => Translations.Get("Turntable.Record"),
                Part.Arm => Translations.Get("Turntable.Arm"),
                Part.Speed => _card._deckFast ? "45 → 33⅓ RPM" : "33⅓ → 45 RPM",
                Part.Volume => Translations.Get("Turntable.Gain"),
                _ => null
            };
        }
        private double? _aim, _preview;
        private double _downAngle, _initialYaw, _initialTime, _lastAngle, _total, _initialSpin;
        private Point _down;
        private long _downTick;
        private bool _park, _moved, _volumePending;
        private MediaSnapshot? _pressedTrack;
        private Pixel _start, _origin;
        private TurntableGesture? _flight;
        private readonly System.Windows.Threading.DispatcherTimer _escape = new() { Interval = TimeSpan.FromMilliseconds(35) };

        private Point Plane(Point p) => new((p.X-Hub.X)/WidthMm, (Hub.Y-p.Y)/WidthMm/ViewTilt);
        private static double Hand(Point p) => Math.Atan2(Arm.X-p.X,Arm.Y-p.Y);
        private Pixel? _dropPoint;
        private bool _hadHardware;
        private Part Hit(Point p) => PartAt(p, Inspection >= .90);

        private Part PartAt(Point p, bool hardware)
        {
            if (!_near && Math.Abs(p.Y - HeaderY) < 15 && Math.Abs(p.X - HeaderX - HeaderStep) < HeaderStep * 1.5)
                return p.X < HeaderX + HeaderStep * .5 ? Part.Style :
                    p.X < HeaderX + HeaderStep * 1.5 ? Part.Top : Part.Close;
            if (!_near)
            {
                var nearest = RailHead + (RailFoot-RailHead)*SleeveCue.Ratio(p);
                if ((nearest-p).Length <= 9) return Part.Rail;
                var v = p-Hub;
                if (v.Length <= PressRadius*.68) return Part.Cover;
                if (v.Length > PressRadius || v.X + Slant*v.Y > Cut*PressRadius) return Part.Body;
                if (v.Y is >= -46 and <= 24 && Math.Abs(v.X) > PressRadius*.55)
                    return v.X < 0 ? Part.Previous : Part.Next;
                return Part.Record;
            }
            var t=Plane(p);
            double angle=Hand(t);
            double radial=double.Hypot(Arm.X-t.X,Arm.Y-t.Y);
            if (hardware && radial < 27) return Part.Speed;
            double r=double.Hypot(t.X,t.Y);
            if (hardware && r < 22) return Part.Pin;
            if (r is >= 130 and <= 164 && Math.Abs(t.Y) <= 48)
                return t.X < 0 ? Part.Previous : Part.Next;
            // The tube crosses the right cue sector. Reserve that sector for
            // changing tracks. The cartridge itself is always below it.
            if (hardware && radial is > 68 and < 251 &&
                Math.Abs(Arm.Delta(angle,_lastYaw-.019))*radial < (radial>192?23:11)) return Part.Arm;
            if (r is >= 138 and <= 164 && t.Y > 0 && Math.Abs(t.X) < 56)
                return Part.Volume;
            return r < 151 ? Part.Record : Part.Body;
        }

        private void CheckEscape(object? sender,EventArgs args)
        {
            if ((NativeMethods.GetAsyncKeyState(0x1B)&0x8000)!=0) { Cancel(); return; }
            if (_flight is not { Target: not null } flight || flight.Hint == "Turntable.Here" ||
                !NativeMethods.GetCursorPos(out var point)) return;
            flight.Sample(new Pixel(point.X, point.Y), Environment.TickCount64);
            if (flight.Target != null) return;
            _routeHint = null;
            InvalidateVisual();
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            if (_card._isClosing || _hit!=Part.None || !NativeMethods.GetCursorPos(out var pos)) return;
            e.Handled=true;
            _down=e.GetPosition(this);
            _dropPoint = null;
            _hadHardware = Inspection >= .90;
            var part=Hit(_down);
            if (part is Part.Arm or Part.Rail && (!Track.CanSeek || Track.Duration<=.1))
            {
                _card.VolumeFeedbackText.Text=Translations.Get("Turntable.NoSeek");
                _card.ShowFeedbackPill(seekError:true);
                return;
            }
            if (!CaptureMouse()) return;
            _hit=part;
            if (_near && part is Part.Record or Part.Volume or Part.Previous or Part.Next or Part.Arm or Part.Pin or Part.Speed)
                Inspect(true);
            _pressedTrack=Track;
            _initialTime=_position;
            _initialSpin=_card._deckAngle;
            _downTick=Environment.TickCount64;
            _moved=false;
            _start=new Pixel(pos.X,pos.Y);
            var q=Plane(_down);
            _lastAngle=Math.Atan2(-q.Y,q.X);
            _total=0;
            _escape.Tick+=CheckEscape;
            _escape.Start();
            if (part==Part.Arm)
            {
                _downAngle=Hand(q);
                _aim=_initialYaw=_lastYaw;
                _preview=_initialTime;
                _park=!Track.IsPlaying;
            }
            else if (part==Part.Record) _preview=_initialTime;
            else if (part==Part.Rail) _preview=SleeveCue.Ratio(_down)*Track.Duration;
            else if (part is Part.Cover or Part.Body && !_near && !_card.IsDesktopPositionLocked)
            {
                if (!NativeMethods.GetWindowRect(new WindowInteropHelper(_card).Handle,out var r)) { Cancel();return; }
                _origin=new Pixel(r.Left,r.Top);
                _flight=new TurntableGesture(_start,MonitorUtil.GetMonitors());
                _flight.Sample(_start,_downTick);
            }
            InvalidateVisual();
        }

        private void Follow(Point p, Pixel cursor)
        {
            _moved |= double.Hypot(cursor.X-_start.X,cursor.Y-_start.Y) > 3*VisualTreeHelper.GetDpi(this).DpiScaleX;
            if (!_moved) return;
            var q=Plane(p);
            if (!_near && _hit is Part.Previous or Part.Next) _hit=Part.Record;
            switch (_hit)
            {
                case Part.Rail:
                    _preview=SleeveCue.Ratio(p)*Track.Duration;
                    break;
                case Part.Cover when _flight!=null:
                case Part.Body when _flight!=null:
                    _flight.Sample(cursor,Environment.TickCount64);
                    _routeHint=_flight.Target==null ? null : _flight.Hint;
                    MovePulledCard(new WindowInteropHelper(_card).Handle,
                        new Pixel(_origin.X+cursor.X-_start.X,_origin.Y+cursor.Y-_start.Y));
                    break;
                case Part.Arm:
                    _aim=Math.Clamp(_initialYaw+Arm.Delta(Hand(q),_downAngle),Arm.Rest,Arm.Angle(1));
                    _park=Arm.RadiusAt(_aim.Value) > (_park?149.6:150.4);
                    _preview=_park?_initialTime:Arm.Progress(_aim.Value)*Track.Duration;
                    break;
                case Part.Record when Track.CanSeek && Track.Duration>.1:
                    if (double.Hypot(q.X,q.Y)<18) break;
                    var angle=Math.Atan2(-q.Y,q.X);
                    _total+=Arm.Delta(angle,_lastAngle);
                    _lastAngle=angle;
                    if (!_near && Track.Lyrics?.Document is { SyncType: not LyricsSyncType.Unsynced, Lines: { Count: > 0 } lines })
                    {
                        _preview = SleeveCue.SelectLine(lines,_initialTime,_total,Track.Duration);
                        break;
                    }
                    double period=_near ? (_card._deckFast?60d/45:1.8) : 30;
                    _preview=Math.Clamp(_initialTime+_total*period/Math.Tau,0,Track.Duration);
                    _card._deckAngle=_initialSpin+(_preview.Value-_initialTime)*360/period;
                    _spin.Angle=_card._deckAngle;
                    break;
                case Part.Volume when !_volumePending && Math.Abs(p.Y-_down.Y)>5:
                    Volume(p.Y<_down.Y?1:-1);
                    _down=p;
                    break;
            }
        }

        private async void Volume(int delta)
        {
            if (_volumePending || !_card.IsCurrentControlSource) return;
            _volumePending=true;
            try
            {
                var result=await _card._audioInteractionService.AdjustCurrentMediaVolumeDetailedAsync(delta);
                if (!_card._isClosing && result.VolumePercent is { } percent)
                    _card.ShowVolumeFeedbackPill(percent);
            }
            catch (Exception ex) { AppLogService.Current?.Info("DesktopCard",ex.Message); }
            finally { _volumePending=false; }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            var p=e.GetPosition(this);
            if (_hit is Part.None or Part.Body)
                _light=new Point(Math.Clamp((p.X-Hub.X)/170,-1,1),Math.Clamp((p.Y-Hub.Y)/132,-1,1));
            if (IsMouseCaptured && NativeMethods.GetCursorPos(out var loc))
                Follow(p,new Pixel(loc.X,loc.Y));
            if (!IsMouseCaptured)
            {
                // A move message can be generated by the window landing under
                // a stationary pointer. Wait for actual screen-space travel.
                if (_dropPoint is { } drop && NativeMethods.GetCursorPos(out var now) &&
                    CapsuleCardGesture.WithinSlop(drop, new Pixel(now.X,now.Y), VisualTreeHelper.GetDpi(this).DpiScaleX))
                    return;
                _dropPoint = null;
                if (_near) Inspect(NearRecord(p));
            }
            UpdatePointer(p);
        }

        private bool NearRecord(Point p)
        {
            // Leave the bearing and arm rest inside the active area, with a
            // little hysteresis at the edge so crossing it does not flutter.
            var local = Plane(p);
            return double.Hypot(local.X, local.Y) <= (_inspecting ? 179 : 164) ||
                (_inspecting && p.X >= Hub.X && p.X < 278 && p.Y is > 36 and < 250);
        }

        private void UpdatePointer(Point p)
        {
            _showHeader = !_near && p.Y < HeaderY + 22 && p.X > HeaderX - 45;
            var target=Hit(p);
            Hover(IsMouseCaptured ? Part.None : target);
            Cursor=target==Part.Body?(_near || _card.IsDesktopPositionLocked ? Cursors.Arrow : Cursors.SizeAll):target==Part.Volume?Cursors.SizeNS:Cursors.Hand;
            InvalidateVisual();
        }

        internal void CancelMove()
        {
            if (_flight is not null) Cancel();
        }

        internal bool Cancel()
        {
            if (_hit==Part.None) return false;
            if (_flight!=null && _moved && !_card._isClosing)
                MovePulledCard(new WindowInteropHelper(_card).Handle,_origin);
            if (_hit==Part.Record) _spin.Angle=_card._deckAngle=_initialSpin;
            ClearGesture();
            return true;
        }
        private void ClearGesture()
        {
            _escape.Stop();
            _escape.Tick-=CheckEscape;
            _hit=Part.None;
            _pressedTrack=null;
            _aim=_preview=null;
            _flight=null;
            _routeHint=null;
            if (IsMouseCaptured) ReleaseMouseCapture();
            if (!IsMouseOver || !NearRecord(Mouse.GetPosition(this))) Inspect(false);
            InvalidateVisual();
        }

        protected override async void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            if (_hit==Part.None) return;
            e.Handled=true;
            if (!NativeMethods.GetCursorPos(out var loc) || (NativeMethods.GetAsyncKeyState(0x1B)&0x8000)!=0)
            { Cancel();return; }
            var p=e.GetPosition(this);
            var cursor=new Pixel(loc.X,loc.Y);
            Follow(p,cursor);
            var hit=_hit;
            var before=_pressedTrack;
            var seconds=_preview;
            var flight=_flight;
            bool moved=_moved,park=_park;
            var origin=_origin;
            ClearGesture();
            if (_card._isClosing) return;
            if (hit is Part.Body or Part.Cover && flight!=null && moved)
            {
                nint hwnd=new WindowInteropHelper(_card).Handle;
                if (!_card._isAutoSecondarySession && TaskbarWindow.IsCardReturnTarget(cursor))
                {
                    _card.ReturnToTaskbar(new Point(cursor.X,cursor.Y));
                    return;
                }
                if (flight.Target is { } screen)
                {
                    _card.LaunchFromDeck(screen,()=>MovePulledCard(hwnd,origin));
                    return;
                }
                _card.EnsurePlacementOnVisibleWorkArea();
                _card.PersistCurrentPosition();
                return;
            }
            if (!moved && PartAt(p,_hadHardware)==hit)
            {
                switch (hit)
                {
                    case Part.Pin:
                        if (_near) _card.CloseTurntableZoom(true);
                        else _card.OpenTurntableZoom();
                        return;
                    case Part.Close: _card.CloseButton_Click(this,e);return;
                    case Part.Top: _card.PinButton_Click(this,e);return;
                    case Part.Style: _card.StyleButton_Click(this,e);return;
                    case Part.Speed:
                        _card._deckFast=!_card._deckFast;
                        Hover(Part.None);
                        Hover(Part.Speed);
                        InvalidateVisual();
                        return;
                }
            }
            if (before==null || !_card.IsCurrentControlSource ||
                _card._mediaSessionService.CurrentSnapshot is not { } current ||
                !PanelSeekConfirmation.SameTrack(before,current)) return;
            if (hit==Part.Arm && park && moved)
            {
                if (current.IsPlaying && current.CanPlayPause)
                    _card.PlayButton_Click(this,e);
                return;
            }
            if (seconds is { } s && (hit == Part.Rail || moved && hit is Part.Arm or Part.Record) && current.CanSeek && current.Duration > .1)
            {
                await _card.CommitDesktopSeekAsync(s,resumeAfterVerified:hit==Part.Arm && !before.IsPlaying);
                return;
            }
            if (moved || PartAt(p,_hadHardware)!=hit) return;
            switch(hit)
            {
                case Part.Previous:_card.PreviousButton_Click(this,e);break;
                case Part.Next:_card.NextButton_Click(this,e);break;
                case Part.Cover when Environment.TickCount64-_downTick<350:
                case Part.Record when Environment.TickCount64-_downTick<285:
                    _card.PlayButton_Click(this,e);break;
            }
        }
    }
}
