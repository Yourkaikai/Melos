using System.Globalization;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Layout;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Resources;

namespace AFMediaBar.Views.Windows;

public partial class DesktopMusicCardWindow
{
    internal static void PrepareTurntableArtwork() => DeckFace.PrepareArtwork();

    internal static Color ReadableTurntableInk(Color foreground, Color background)
    {
        if (PanelArtworkPalettePolicy.ContrastRatio(foreground, background) >= 4.5) return foreground;
        return PanelArtworkPalettePolicy.ContrastRatio(Colors.Black, background) >= 4.5 ? Colors.Black : Colors.White;
    }

    private DeckFace? _deck, _zoomDeck;
    private double _deckAngle;
    private bool _deckFast;
    private void SyncTurntableHost(DesktopCardStyle style)
    {
        bool turntable = style == DesktopCardStyle.Turntable;
        ApplyBackgroundMaterial(ColorFieldBaseBrush.Opacity);
        if (turntable)
        {
            if (_deck == null)
            {
                _deck = new DeckFace(this, false);
                // A paused player may not publish another tick after a pull or style switch.
                _deck.UpdatePlayback(_seekConfirmation.Peek(_snapshot, DateTimeOffset.UtcNow).Position);
                TurntableHost.Children.Add(_deck);
                _deck.EnsureSleeve();
                TurntableHost.Visibility = Visibility.Visible;
            }
            _deck.InvalidateVisual();
        }
        else if (_deck != null)
        {
            CloseTurntableZoom();
            _deck.Cancel();
            _deck.FinishPull(false);
            _deck.DetachPress();
            CardSurface.Clip = null;
            TurntableHost.Children.Clear();
            TurntableHost.Visibility = Visibility.Collapsed;
            _deck = null;
        }
    }

    private sealed partial class DeckFace : Grid
    {
        private readonly DesktopMusicCardWindow _card;
        private readonly bool _near;
        private MediaSnapshot Track => _card._snapshot;
        private double _position;
        internal double Playhead => _position;
        private static Point Hub => new(DesktopCardLayoutPolicy.SpindleX, DesktopCardLayoutPolicy.SpindleY);
        private const double WidthMm = DesktopCardLayoutPolicy.PlatterRadius / 150;
        private const double TextX = 410;
        private const double LyricWidth = 246, LyricSize = 14, LeadSize = 20;
        private const double HeaderX = 399, HeaderY = 78, HeaderStep = 27;
        private double ViewTilt => _near ? .929 - _light.Y * .05 : 1;
        private double Seconds => _preview ?? _position;
        private double Ratio => Track.Duration > 0 ? Math.Clamp(Seconds / Track.Duration, 0, 1) : 0;
        private double _lastYaw = double.NaN;
        private readonly TurntablePickup? _pickup;
        private double _armStart, _armDestination, _clearance, _initialLift;
        private long _cueStart;
        private readonly System.Windows.Threading.DispatcherTimer _cue = new() { Interval = TimeSpan.FromMilliseconds(24) };
        private double _phase = 1;
        private double _liftRadius = 16;
        private CapsuleCardGesture.DeckPose _pose = CapsuleCardGesture.Pose(1);
        private readonly StreamGeometry _opening = new();
        private bool _moving;
        private long _lastFrame;
        private double _goal, _speed, _from, _slope, _elapsed, _duration;
        private Action<Rect, double>? _land;
        internal double RevealPhase => _phase;
        private string? _routeHint;
        private Point _light;
        private readonly RotateTransform _spin;
        private readonly Dictionary<(string, double, double, Brush, bool, bool, bool), FormattedText> _text = new();
        private Typeface? _customTypeface, _leadTypeface;
        private static readonly Typeface SongType = new(new FontFamily("Georgia, Noto Serif SC, Source Han Serif SC, SimSun, Microsoft YaHei UI"),
            FontStyles.Normal, FontWeights.Medium, FontStretches.Normal);
        private static readonly Typeface UIType = new("Segoe UI, Microsoft YaHei UI");
        private static Geometry Icon(string path)
        {
            var geom = Geometry.Parse(path);
            geom.Freeze();
            return geom;
        }

        // The source files are transparent renders of the same mechanism as
        // the close-up. Decode at the maximum useful size for the small face.
        // Decode the embedded PNGs once while the capsule folds. All decoded
        // sources are frozen before the UI reads them, including on a fast pull.
        private static readonly Lazy<Task> Artwork = new(() => Task.Run(() => { _ = Plate.Wand; }));
        internal static void PrepareArtwork() => _ = Artwork.Value;

        private static class Plate
        {
            internal static readonly BitmapSource Vinyl = Load("Vinyl", 768);
            internal static readonly BitmapSource Pin = Load("axis0", 64);
            internal static readonly BitmapSource Pivot = Load("mount0", 180);
            internal static readonly BitmapSource[] Wand = Enumerable.Range(0,5).Select(i => Load("pickup" + i, 230)).ToArray();
            private static BitmapSource Load(string file, int pixels)
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.UriSource = new Uri($"pack://application:,,,/AFMediaBar;component/Assets/Turntable/{file}.png");
                image.DecodePixelWidth = pixels;
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.EndInit();
                image.Freeze();
                return image;
            }
        }

        internal DeckFace(DesktopMusicCardWindow card, bool near)
        {
            _card = card;
            _near = near;
            Width = DesktopCardLayoutPolicy.DeckWidth;
            Height = DesktopCardLayoutPolicy.DeckHeight;
            _spin = new RotateTransform(card._deckAngle);
            SetResourceReference(PlayerFontProperty, "AppPlayerTextFontFamily");
            if (near)
            {
                _pickup = new TurntablePickup(Hub,WidthMm,Width,Height);
                Children.Add(_pickup.View);
            }
            _cue.Tick += (_, _) => InvalidateVisual();
            Focusable = true;
            SnapsToDevicePixels = false;
            FocusVisualStyle = null;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
            TextOptions.SetTextRenderingMode(this, TextRenderingMode.Grayscale);
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
            IsVisibleChanged += (_, _) => { if (!IsVisible) { _cue.Stop(); Cancel(); ResetInspection(); } };
            MouseLeave += (_, _) => { _showHeader = false; Hover(Part.None); if (!IsMouseCaptured) { Inspect(false); _light = default; InvalidateVisual(); } };
            MouseEnter += (_, _) => InvalidateVisual();
            LostMouseCapture += (_, _) => Cancel();
        }

        private static readonly DependencyProperty InspectionProperty = DependencyProperty.Register(
            "Inspection", typeof(double), typeof(DeckFace),
            new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender,
                (d,e) =>
                {
                    var face = (DeckFace)d;
                    if ((double)e.NewValue >= 1 && face.IsMouseOver && !face.IsMouseCaptured)
                        face.UpdatePointer(Mouse.GetPosition(face));
                }));
        private double Inspection => _near ? 1 : (double)GetValue(InspectionProperty);
        private bool _inspecting;
        private double _liftAngle, _retireAngle, _retireFrom;

        private double CoverAngle
        {
            get
            {
                if (_near || _inspecting) return _spin.Angle;
                if (_phase < 1) return CapsuleCardGesture.SettleCover(_liftAngle, _phase / .84);
                return _retireFrom > 0
                    ? CapsuleCardGesture.SettleCover(_retireAngle, 1 - Inspection / _retireFrom) : 0;
            }
        }

        private void ResetInspection()
        {
            if (_near) return;
            _inspecting = false;
            _retireFrom = 0;
            BeginAnimation(InspectionProperty, null);
            SetValue(InspectionProperty, 0d);
            _hover = Part.None;
            ToolTip = null;
        }

        // No MouseEnter trigger. Dropping the card leaves the pointer on the
        // spindle. Only a subsequent move or press should expose the controls.
        private void Inspect(bool open)
        {
            if (_near || open == _inspecting || _phase < 1 || _card._pull != null) return;
            double from = Inspection, to = open ? 1 : 0;
            if (open)
                _spin.Angle = _card._deckAngle = CoverAngle;
            else
            {
                _retireAngle = _spin.Angle;
                _retireFrom = from;
            }
            _inspecting = open;
            _card.SyncAmbientMotionSubscription();
            BeginAnimation(InspectionProperty, null);
            if (from == to || !DesktopMotion.UseDecorativeEffects || SystemParameters.HighContrast || !IsVisible)
            {
                SetValue(InspectionProperty, to);
                return;
            }
            SetValue(InspectionProperty, from);
            var animation = new DoubleAnimation(from, to,
                TimeSpan.FromMilliseconds(Math.Max(70, (open ? 400 : 460) * Math.Abs(to - from))))
            {
                BeginTime = TimeSpan.FromMilliseconds(open && from == 0 && _hit == Part.None ? 105 : 0)
            };
            Timeline.SetDesiredFrameRate(animation, Math.Clamp(DisplayRefreshRatePolicy.CurrentDesiredFrameRate, 1, 120));
            BeginAnimation(InspectionProperty, animation);
        }

        internal bool NeedsFrames => _near || _inspecting || _rowTravel > 0;

        internal void Spin(double dt)
        {
            if (_rowTravel > 0)
            {
                // Reuse the budgeted turntable frames. No idle subscription.
                _rowTravel = Math.Max(0, _rowTravel - dt / .24);
                InvalidateVisual();
            }
            if (_hit == Part.Record || (!_near && !_inspecting)) return;
            if (!_near) dt *= CapsuleCardGesture.Ease(Inspection, .33, .84);
            _card._deckAngle = (_card._deckAngle + dt * (_card._deckFast ? 270 : 200)) % 360;
            _spin.Angle = _card._deckAngle;
        }

        internal void UpdatePlayback(double seconds)
        {
            _position = double.IsFinite(seconds) ? Math.Max(0, seconds) : 0;
            if (!_near && _card._zoomDeck != null) return;
            if (_pressedTrack != null && _hit is Part.Arm or Part.Rail or Part.Record or Part.Previous or Part.Next or Part.Volume &&
                !PanelSeekConfirmation.SameTrack(_pressedTrack, Track))
                Cancel();
            _spin.Angle = _card._deckAngle;
            InvalidateVisual();
        }

        internal void StartLift(LiftedAlbum? album)
        {
            StopPullMotion();
            ResetInspection();
            _liftAngle = album?.Angle ?? 0;
            _phase = 0;
            _speed = 0;
            _liftRadius = 16;
            if (album is not { } handoff) return;
            _liftRadius = handoff.Radius / _card._activeScale;
            _spin.Angle = _card._deckAngle = handoff.Angle;
            if (_card._pull is { Animate: true }) StartPullMotion();
        }

        internal Rect TrackPull(double goal, string? hint, bool animate)
        {
            if (_routeHint != hint) InvalidateVisual();
            _routeHint = hint;
            _goal = goal;
            if (!animate) _phase = goal;
            else if (_phase != goal || _speed != 0) StartPullMotion();
            return _card.CardSurface.Clip != _opening || _phase == 0 || !animate
                ? DrawPose(_phase) : _pose.Aperture;
        }

        private Rect DrawPose(double phase)
        {
            _phase = phase;
            _pose = CapsuleCardGesture.Pose(phase, _liftRadius);
            EnsureSleeve();
            InvalidateVisual();
            return _pose.Aperture;
        }

        private void StartPullMotion()
        {
            if (_moving) return;
            _moving = true;
            _lastFrame = System.Diagnostics.Stopwatch.GetTimestamp();
            CompositionTarget.Rendering += AdvancePull;
        }

        internal void StopPullMotion()
        {
            if (_moving) CompositionTarget.Rendering -= AdvancePull;
            _moving = false;
            _land = null;
        }

        private void AdvancePull(object? sender, EventArgs args)
        {
            if (_card._isClosing || !_card.IsVisible || _card._deck != this || _card.CardRoot.Opacity == 0)
            {
                StopPullMotion();
                return;
            }
            long stamp = System.Diagnostics.Stopwatch.GetTimestamp();
            double dt = System.Diagnostics.Stopwatch.GetElapsedTime(_lastFrame, stamp).TotalSeconds;
            if (dt < .85 / Math.Clamp(DisplayRefreshRatePolicy.CurrentDesiredFrameRate, 1, 144)) return;
            _lastFrame = stamp;
            if (_land is { } place)
            {
                _elapsed += Math.Min(dt, .04);
                double t = _elapsed / _duration;
                if (t >= 1) { FinishPull(false); return; }
                double phase = CapsuleCardGesture.LandPhase(_from, _slope, t);
                place(DrawPose(phase), phase);
            }
            else if (_card._pull != null)
            {
                double phase = CapsuleCardGesture.FollowPhase(_phase, _goal, ref _speed, dt);
                _card.PlacePullFrame(DrawPose(phase), phase, dt);
                if (phase == _goal && _speed == 0 && _card.RemainingLift == default) StopPullMotion();
            }
            else StopPullMotion();
        }

        internal void FinishPull(bool animate, Action<Rect, double>? place = null)
        {
            StopPullMotion();
            _routeHint = null;
            if (place != null) _dropPoint = _card._pullCursor;
            if (animate && _phase < 1 && place != null)
            {
                _from = _phase;
                _duration = .145 + .195 * (1 - _from);
                _slope = _speed * _duration;
                _elapsed = 0;
                _land = place;
                place(_pose.Aperture, _from);
                StartPullMotion();
                return;
            }

            _card.CardTranslate.X = _card.CardTranslate.Y = 0;
            _phase = 1;
            _speed = 0;
            _pose = CapsuleCardGesture.Pose(1);
            EnsureSleeve();
            InvalidateVisual();
        }

        private static T Cold<T>(T value) where T : Freezable { value.Freeze(); return value; }
        private static SolidColorBrush Ink(Color color) => Cold(new SolidColorBrush(color));
        private static Pen Stroke(Brush brush, double width) => Cold(new Pen(brush,width)
            { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round });
        private Color? _tint;
        private (Color Ground, Color Ink, bool Contrast, PlayerVisualTheme Theme) _colourContext;
        private Brush? _solidDeck;
        private bool _pale;
        private Brush _ink = Brushes.White, _accent = Brushes.Beige, _bed = Brushes.Black;
        private Brush _bevel = Brushes.DimGray, _bounce = Brushes.Transparent, _stone = Brushes.White;
        private static readonly Geometry RimEngraving = CutRim();
        private static readonly Pen _knurl = Stroke(Ink(Color.FromArgb(144, 7, 7, 8)), .54);
        private static Geometry CutRim()
        {
            var lines = new StreamGeometry();
            using (var cut = lines.Open())
            {
                foreach (double axis in new[] { 0d, Math.PI, -Math.PI / 2 })
                for (int i = -11; i <= 11; ++i)
                {
                    double a = axis + .024 * i;
                    double cos = Math.Cos(a), sin = Math.Sin(a);
                    double length = i % 5 == 0 ? 1.84 : 1.14;
                    cut.BeginFigure(new Point(100.62 * cos, 100.62 * sin), false, false);
                    cut.LineTo(new Point((100.62 - length)*cos, (100.62 - length)*sin), true, false);
                }
            }
            return Cold(lines);
        }
        private Pen _fine = new(Brushes.Gray, .42), _cut = new(Brushes.Gray, .72);
        private ImageSource? _label;
        private ImageBrush? _art;
        private double _pixels;

        private static readonly DependencyProperty PlayerFontProperty = DependencyProperty.Register(
            "PlayerFont", typeof(FontFamily), typeof(DeckFace),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender,
                (d, args) =>
                {
                    var face = (DeckFace)d;
                    var appearance = SettingsManager.Current.Appearance;
                    bool preset = !face._near && string.IsNullOrEmpty(appearance.ActivePlayerFont) &&
                        (!appearance.ApplyFontsToPlayerAndLyrics ||
                        (appearance.LatinFont == AppearanceSettings.Default.LatinFont &&
                         appearance.CjkFont == AppearanceSettings.Default.CjkFont));
                    face._customTypeface = preset ? SongType : args.NewValue is FontFamily family
                        ? new Typeface(family, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal)
                        : null;
                    face._leadTypeface = preset ? SongType : args.NewValue is FontFamily lead
                        ? new Typeface(lead, FontStyles.Normal, FontWeights.Medium, FontStretches.Normal)
                        : null;
                    face._text.Clear();
                }));

        private void Palette()
        {
            var field = _card._activeColorField;
            var pale = field.IsLightSurface;
            var tint = field.Orb1Core;
            double pixels = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            bool contrast = SystemParameters.HighContrast;
            var context = (contrast ? SystemColors.WindowColor : field.FieldMid, SystemColors.WindowTextColor, contrast, _card._appliedVisualTheme);
            if (tint != _tint || pale != _pale || pixels != _pixels || _colourContext != context)
            {
                _colourContext = context;
                _tint = tint;
                _pale = pale;
                _pixels = pixels;
                _text.Clear();
                _ink = Ink(pale ? Color.FromRgb(32,30,27) : Color.FromRgb(245,241,232));
                var accent = Mix(pale ? Color.FromRgb(75,60,47) : Color.FromRgb(236,225,204), tint, pale ? .17 : .22);
                _accent = Ink(accent);
                _solidDeck = _near && !contrast && _card._appliedVisualTheme == PlayerVisualTheme.SolidColor
                    ? Ink(field.FieldMid) : null;
                if (contrast) _ink = _accent = SystemColors.WindowTextBrush;
                else if (_solidDeck != null || (!_near && _card._appliedVisualTheme != PlayerVisualTheme.Default))
                {
                    _ink = Ink(ReadableTurntableInk(((SolidColorBrush)_ink).Color, field.FieldMid));
                    _accent = Ink(ReadableTurntableInk(accent, field.FieldMid));
                }
                var metal = Mix(Color.FromRgb(201,181,151), tint, .40);
                var glint = Mix(metal, Colors.White, .82);
                var shade = Mix(metal, Colors.Black, .73);
                _bevel = Cold(new LinearGradientBrush
                {
                    StartPoint = new Point(.19,.02), EndPoint = new Point(.80,.98),
                    GradientStops = { new(shade,0), new(glint,.13), new(metal,.22),
                        new(shade,.42), new(Mix(metal,Colors.Black,.85),.61),
                        new(metal,.8), new(glint,.89), new(shade,1) }
                });
                FinishPalette(tint, metal, glint, pale);
                _fine = Stroke(Ink(Alpha(glint,136)),.44);
                _cut = Stroke(_bevel,.85);
                _bounce = Cold(new RadialGradientBrush(Alpha(tint,68),Alpha(tint,0)));
                _stone = Cold(new RadialGradientBrush
                {
                    GradientOrigin = new Point(.31,.25),
                    GradientStops = { new(Colors.White,0),new(Mix(tint,glint,.44),.19),
                        new(Mix(tint,shade,.3),.53),new(shade,.77),new(metal,1) }
                });
                if (_pickup != null) _pickup.ReflectedLight = Mix(Color.FromRgb(141,144,151),tint,.34);
            }
            var image = _card._hideArtwork ? null : Track.Artwork;
            if (ReferenceEquals(image,_label)) return;
            _label = image;
            _art = image == null ? null : new ImageBrush(image) { Stretch = Stretch.UniformToFill };
            if (_art?.CanFreeze == true) _art.Freeze();
        }

        private FormattedText Measure(string text, double size, double width, Brush ink, bool song, bool active = false, bool single = false)
        {
            var key = (text, size, width, ink, song, active, single);
            if (_text.TryGetValue(key, out var cached)) return cached;
            if (_text.Count > 92) _text.Clear();

            var glyph = new FormattedText(text.ReplaceLineEndings(" "), CultureInfo.CurrentUICulture,
                Components.KineticLyricPresenter.UseRtlShaping(text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight, song ? (size == 12 && ink == _lightInk && _customTypeface == SongType ? ArtistFace :
                    (active ? _leadTypeface : _customTypeface) ?? SongType) : UIType,
                size, ink, _pixels);
            if (song && width > 0 && glyph.Width > width)
            {
                double fit = size * width / glyph.Width;
                double floor = size >= 19 ? 16 : 12;
                // Leave a complete phrase on one line when it only needs a small reduction.
                bool wrap = !single && fit < (active && size == LeadSize ? 14.5 : floor);
                glyph.SetFontSize(wrap ? Math.Clamp(1.84 * fit, floor, Math.Max(floor, size * .91)) : single ? Math.Max(floor, fit * .99) : fit * .99);
                // Allow a third line only for measuring the active lyric. If it
                // appears, DrawActiveLine will use an unwrapped reading window.
                glyph.MaxLineCount = wrap ? (active ? 3 : 2) : 1;
                if (wrap) glyph.LineHeight = size >= 19 ? 21 : 16;
            }
            else glyph.MaxLineCount = 1;
            if (width > 0)
            {
                glyph.MaxTextWidth = width;
                glyph.Trimming = TextTrimming.CharacterEllipsis;
                glyph.TextAlignment = !song ? TextAlignment.Center :
                    glyph.FlowDirection == FlowDirection.RightToLeft ? TextAlignment.Right : TextAlignment.Left;
            }
            _text[key] = glyph;
            return glyph;
        }

        private void Print(DrawingContext g, string? text, double x, double y, double size, double width, Brush brush,
            double alpha = 1, bool song = false)
        {
            if (string.IsNullOrWhiteSpace(text) || alpha < .01) return;
            var glyph = Measure(text, size, width, brush, song);
            g.PushOpacity(alpha);
            g.DrawText(glyph, new Point(x - width / 2, y - glyph.Height / 2));
            g.Pop();
        }

        protected override void OnRender(DrawingContext g)
        {
            base.OnRender(g);
            Palette();
            if (!_near)
            {
                DrawSleeve(g);
                return;
            }
            var face = new Rect(0, 0, Width, Height);
            // The close-up has a separate HWND. Supply its own matching solid surface.
            bool contrast = SystemParameters.HighContrast;
            g.DrawRectangle(contrast ? SystemColors.WindowBrush : _solidDeck ?? _bed, null, face);
            if (_solidDeck == null && !contrast)
            {
                g.DrawRectangle(_wash, null, face);
                g.DrawRectangle(_reflection, null, face);
                g.DrawRectangle(Brushing, null, face);
            }
            if (_phase is > .16 and < .98)
            {
                double light = CapsuleCardGesture.Ease(_phase, .16, .5) * (1 - CapsuleCardGesture.Ease(_phase, .70, .98));
                g.PushOpacity(.52 * light);
                g.DrawGeometry(null, _cut, _opening);
                g.Pop();
            }
            DrawRecord(g);
            if (_pose.Words > 0)
            {
                g.PushOpacity(_pose.Words);
                DrawInfo(g);
                g.Pop();
            }
            if (_pose.Controls > 0)
            {
                g.PushOpacity(_pose.Controls);
                g.PushTransform(Cold(new TranslateTransform(0, 5 * (1 - _pose.Controls))));
                DrawTransport(g);
                g.Pop();
                g.Pop();
            }
        }

        private double ArmPose()
        {
            double goal = _aim ?? (Track.IsPlaying ? TurntableArm.Angle(Ratio) : TurntableArm.Rest);
            bool hand = _hit == Part.Arm;
            if (Inspection == 0 || !DesktopMotion.UseDecorativeEffects || hand || !double.IsFinite(_lastYaw) || !IsVisible)
            {
                _cue.Stop();
                _clearance = hand ? 1 : 0;
                return _lastYaw = goal;
            }
            if (!_cue.IsEnabled && Math.Abs(_lastYaw-goal)<.018 && _clearance==0)
                return _lastYaw = goal;
            if (!_cue.IsEnabled || Math.Abs(_armDestination-goal)>.04)
            {
                _armStart = _lastYaw;
                _initialLift = _clearance;
                _armDestination = goal;
                _cueStart = Environment.TickCount64;
                _cue.Start();
            }
            // The stylus clears the groove before swinging and settles after the yaw stops.
            double t = Math.Clamp((Environment.TickCount64-_cueStart)/(155+Math.Abs(_armStart-goal)*510),0,1);
            double travel = Math.Clamp((t-.16)/.66,0,1);
            _clearance = Math.Min(1,Math.Min(_initialLift+t/.16,(1-t)/.18));
            if (t>=1) _cue.Stop();
            return _lastYaw = _armStart+(goal-_armStart)*travel*travel*(3-2*travel);
        }

        private void DrawRecord(DrawingContext g)
        {
            double scale = WidthMm;
            double grow = _pose.Vinyl;
            double r = _pose.Radius;
            var detail = CapsuleCardGesture.Inspect(_pose, Inspection, _art != null);
            double angle = TurntableArm.Rest + (ArmPose() - TurntableArm.Rest) * detail.Travel;
            double lift = Math.Max(_clearance, detail.Clearance);
            g.PushTransform(Cold(new TranslateTransform(Hub.X,Hub.Y)));
            g.PushTransform(Cold(new ScaleTransform(1, 1 + (ViewTilt - 1) * grow)));
            g.PushOpacity(grow);
            // The plinth shares the sleeve's colour. A recessed lip catches the
            // same light as the spindle and stays fixed when the record rotates.
            g.DrawEllipse(_bounce,null,new Point(-9,5),r*1.43,r*1.28);
            g.PushOpacity(.62 * (1 - detail.Hardware));
            g.DrawEllipse(SeatShadow, null, new Point(1,4),r*1.12,r*1.12);
            g.Pop();
            if (detail.Hardware > 0)
            {
                g.PushOpacity(detail.Hardware);
                Seat(g, r);
                g.DrawEllipse(Ink(Color.FromRgb(17,17,18)),_cut,new Point(),r+5.4,r+5.4);
                g.DrawEllipse(_bevel,null,new Point(0,.7),r+3.25,r+3.25);
                g.DrawEllipse(Brushes.Black,_fine,new Point(),r+1.7,r+1.7);
                g.Pop();
            }
            g.PushTransform(Cold(new RotateTransform(_light.X*8-_light.Y*5)));
            g.DrawImage(Plate.Vinyl,new Rect(-r,-r,2*r,2*r));
            g.DrawEllipse(_tone, _fine, new Point(), r, r);
            g.Pop();
            if (grow > .99 && detail.Hardware > 0)
            {
                // The engraved ticks are machined into the moving rim.
                if (r < 97) g.PushTransform(Cold(new ScaleTransform(r / 97, r / 97)));
                g.PushOpacity(detail.Hardware);
                g.DrawGeometry(null, _knurl, RimEngraving);
                g.Pop();
                if (r < 97) g.Pop();
                DrawGrooveCue(g, r);
            }
            if (_hit==Part.Arm && !_park)
            {
                double groove=TurntableArm.Radius(Ratio)*scale;
                g.DrawEllipse(null,Stroke(_accent,.86),new Point(),groove,groove);
            }
            g.Pop();
            double label = detail.Label;
            bool rotating = _near || _inspecting;
            bool settling = !rotating && (_phase < 1 || Inspection > 0);
            if (rotating) g.PushTransform(_spin);
            else if (settling) g.PushTransform(Cold(new RotateTransform(CoverAngle)));
            g.DrawEllipse((Brush?)_art ?? _bed, _fine, new Point(),label,label);
            if (_art == null)
            {
                // Keep a pressed centre even for a deliberately hidden sleeve.
                g.DrawEllipse(null, _rimCut, new Point(), label * .85, label * .85);
                g.DrawEllipse(_recess, _fine, new Point(), label * .24, label * .24);
                g.DrawEllipse(Brushes.Black, _cut, new Point(), label * .098, label * .098);
            }
            if (rotating || settling) g.Pop();
            double pin = 4.7 * detail.Hardware;
            if (pin > 0)
            {
                g.DrawImage(Plate.Pin,new Rect(-pin,-pin,2*pin,2*pin));
                g.DrawEllipse(_stone,_fine,new Point(),pin*.63,pin*.63);
                g.DrawEllipse(Brushes.White,null,new Point(-pin*.20,-pin*.26),pin*.11,pin*.09);
            }
            g.Pop();
            g.Pop();
            if (detail.Arm <= 0) return;
            if (_pickup != null) _pickup.Pose(angle,lift,ViewTilt,_light);
            g.PushOpacity(detail.Arm);
            g.PushTransform(Cold(new TranslateTransform(Hub.X,Hub.Y)));
            g.PushTransform(Cold(new ScaleTransform(scale,scale*ViewTilt)));
            g.PushTransform(Cold(new TranslateTransform(TurntableArm.X,-TurntableArm.Y)));
            BearingSeat(g);
            g.DrawEllipse(_bevel, _cut, new Point(), 28.5,28.5);
            g.DrawEllipse(Brushes.Black,_fine,new Point(),26,26);
            if (_pickup == null) g.DrawImage(Plate.Pivot,new Rect(-27,-27,54,54));
            else g.DrawEllipse(Ink(Color.FromArgb(95,0,0,0)),null,new Point(2,5),25,24);
            g.PushTransform(Cold(new RotateTransform(angle*180/Math.PI)));
            for (int j=0; j<4; j++)
                g.DrawLine(Stroke(Ink(Color.FromArgb(48,0,0,0)),8+j*4),new Point(4+lift*2,-23),new Point(4+lift*2,235+lift*6));
            if (_pickup!=null)
            {
                g.Pop();g.Pop();g.Pop();g.Pop();g.Pop();
                return;
            }
            double l = Math.Clamp((angle+.05+_light.X*.12-_light.Y*.05)/.2,0,4);
            int index = Math.Min(3,(int)l);
            var target = new Rect(-36,-66-lift*4,72,316);
            g.DrawImage(Plate.Wand[index],target);
            g.PushOpacity(l-index);
            g.DrawImage(Plate.Wand[index+1],target);
            g.Pop();g.Pop();g.Pop();g.Pop();g.Pop();g.Pop();
        }

        private void DrawActiveLine(DrawingContext g, LyricLine line, double center, double column)
        {
            // Short lines and normal two-line phrases keep their original typesetting.
            // Only a line that would exceed both rows needs a moving window.
            var words = LyricLanguagePresentationPolicy.ResolveLine(line,
                LyricLanguagePresentationPolicy.OutsideCapsule(SettingsManager.Current.LyricsLanguageMode));
            var glyph = Measure(words.PrimaryText, LeadSize, column, _ink, true, active: true);
            if (glyph.MaxLineCount > 2 && glyph.Height > 2 * glyph.LineHeight)
            {
                var full = Measure(words.PrimaryText, 16, 0, _ink, true, active: true);
                double progress = LyricHighlightPolicy.ResolveProgress(line, Seconds) ?? 0;
                double offset = Components.LyricScrollViewport.Offset(full.Width, column, progress,
                    DesktopMotion.UseContinuousMotion && !SystemParameters.HighContrast);
                double left = TextX - column / 2;
                g.PushClip(Cold(new RectangleGeometry(new Rect(left, center - 21, column, 42))));
                g.DrawText(full, new Point(full.FlowDirection == FlowDirection.RightToLeft ? left + column + offset : left - offset, center - full.Height / 2));
                g.Pop();
                return;
            }
            if (!string.IsNullOrWhiteSpace(words.SecondaryText) && glyph.Height < 32)
            {
                center -= 7;
                g.DrawText(Measure(words.SecondaryText, 13, column, _ink, true, single: true),
                    new Point(TextX - column / 2, center + 15));
            }
            g.DrawText(glyph, new Point(TextX - column / 2, center - glyph.Height / 2));
        }

        private LyricLine? _lastVerse;
        private double _lastVerseTime, _rowTravel;

        // Advance only on a normal adjacent lyric boundary. Seeking, changing
        // songs and opening the deck must show the correct line immediately.
        private void FollowVerse(IReadOnlyList<LyricLine>? lines, int index)
        {
            var line = index >= 0 ? lines![index] : null;
            if (!Track.IsPlaying || _preview.HasValue ||
                _phase < 1 || _card._pull != null || SystemParameters.HighContrast ||
                !DesktopMotion.UseContinuousMotion || Seconds - _lastVerseTime is < 0 or > .32)
                _rowTravel = 0;
            else if (!ReferenceEquals(line, _lastVerse))
            {
                _rowTravel = index > 0 && ReferenceEquals(lines![index - 1], _lastVerse) ? 1 : 0;
                if (_rowTravel > 0) _card.SyncAmbientMotionSubscription();
            }
            _lastVerse = line;
            _lastVerseTime = Seconds;
        }

        private void DrawRollingVerse(DrawingContext g, IReadOnlyList<LyricLine> lines, int index)
        {
            var remaining = CapsuleCardGesture.Ease(_rowTravel, 0, 1);
            for (int i = Math.Max(0, index - 3); i <= Math.Min(lines.Count - 1, index + 2); i++)
            {
                double row = i - index + remaining;
                double d = Math.Abs(row);
                double alpha = RowOpacity(d);
                if (alpha < .01) continue;
                var line = lines[i];
                double y = Hub.Y + DesktopCardLayoutPolicy.LyricOffset(row);
                g.PushOpacity(alpha);
                if (d < 1)
                {
                    var lead = Measure(line.Text, LeadSize, LyricWidth, _ink, true, active: true);
                    double small = PreviewScale(lead);
                    if (small == 1)
                    {
                        var preview = Measure(line.Text, LyricSize, LyricWidth, _ink, true);
                        small = Math.Clamp(preview.Width / Math.Max(1, lead.Width), .70, 1);
                    }
                    double scale = 1 + (small - 1) * d;
                    g.PushTransform(Cold(new TranslateTransform(RowInset(d), 0)));
                    g.PushTransform(Cold(new ScaleTransform(scale,scale,TextX - LyricWidth / 2,y)));
                    DrawActiveLine(g, line, y, LyricWidth);
                    g.Pop();
                    g.Pop();
                }
                else
                    DrawNeighbor(g, line, y, d);
                g.Pop();
            }
        }

        // Keep a two-line phrase broken at the same word throughout its trip
        // through the reading line. Only the size and ink change as it moves.
        private static double PreviewScale(FormattedText lead) =>
            lead.MaxLineCount > 1 && lead.Height > lead.LineHeight && lead.Height <= 2 * lead.LineHeight
                ? 16d / 21 : 1;

        private void DrawNeighbor(DrawingContext g, LyricLine line, double y, double distance)
        {
            double x = TextX - LyricWidth / 2 + RowInset(distance);
            var lead = Measure(line.Text, LeadSize, LyricWidth, _ink, true, active: true);
            double scale = PreviewScale(lead);
            var glyph = scale < 1 ? lead : Measure(line.Text, LyricSize, LyricWidth, _ink, true);
            if (scale < 1) g.PushTransform(Cold(new ScaleTransform(scale,scale,x,y)));
            g.DrawText(glyph, new Point(x, y - glyph.Height / 2));
            if (scale < 1) g.Pop();
        }

        private static double RowInset(double distance) => 2 * distance + 2 * Math.Max(0, distance - 1);

        private double RowOpacity(double distance)
        {
            double outer = _pale ? .65 : .57;
            if (distance <= 1) return 1 - .23 * distance;
            if (distance <= 2) return .77 + (outer - .77) * (distance - 1);
            return outer * (1 - CapsuleCardGesture.Ease(distance, 2, DesktopCardLayoutPolicy.VerseFadeEnd));
        }

        private void DrawInfo(DrawingContext g)
        {
            const double column = LyricWidth;
            var lines = Track.Lyrics?.Document.Lines;
            bool hasVerse = _card._lyricsVisible && lines is { Count: > 0 };
            int index = hasVerse ? LyricLineIndexPolicy.FindIndex(lines!, Seconds) : -1;
            FollowVerse(lines, index);
            bool prelude = hasVerse && index < 0;
            if (prelude) index = 0;
            var title = string.IsNullOrWhiteSpace(Track.Title) ? Translations.Get("Panel.FullPanel.NoMedia") : Track.Title;
            double center = Hub.Y;
            if (index >= 0) DrawCredits(g, title, Track.Artist ?? string.Empty);
            // Anchor the line to the bearing side as the case opens. Short lines
            // can be read before the full column has unfolded.
            double available = _pose.Aperture.Right - (TextX - column / 2) - 16;
            double room = Math.Clamp(available, 0, column);
            if (room < column)
            {
                double needed = column;
                if (index >= 0 && lines != null)
                {
                    var text = Measure(lines[index].Text, LeadSize, column, _ink, true, active: true);
                    needed = text.MaxLineCount > 2 ? column : Math.Clamp(text.Width, 140, column);
                }
                double scale = Math.Min(1, room / needed);
                // Keep the first character fixed while the space opens on its right.
                g.PushTransform(Cold(new ScaleTransform(scale, scale, TextX - column / 2, center)));
            }
            if (index < 0 || lines == null)
            {
                var name = Measure(title, 21, column, _ink, true);
                var credit = Measure(Track.Artist ?? string.Empty, 14, column, _accent, true);
                bool showArtist = !string.IsNullOrWhiteSpace(Track.Artist);
                double y = center - (name.Height + (showArtist ? credit.Height + 13 : 0)) / 2;
                g.DrawText(name, new Point(TextX - column / 2, y));
                if (showArtist) g.DrawText(credit, new Point(TextX - column / 2, y + name.Height + 13));
            }
            else if (_rowTravel > 0)
                DrawRollingVerse(g, lines, index);
            else
            {
                // Reserve the first line during the intro so the inscription
                // stays on the plinth as the artist begins to sing.
                if (prelude) g.PushOpacity(.60);
                DrawActiveLine(g, lines[index], center, column);
                if (prelude) g.Pop();
                double inner = 1;
                for (int distance = 1; distance <= 2; distance++)
                {
                    double reveal = distance == 1 ? CapsuleCardGesture.Ease(_phase, .755, .915)
                        : CapsuleCardGesture.Ease(_phase, .81, .98) * CapsuleCardGesture.Ease(inner, .20, .95);
                    if (reveal <= 0) break;
                    int above = index - distance, below = index + distance;
                    if (available < column + 12 + RowInset(distance))
                    {
                        // Keep each pair together until the longer line fits.
                        double a = above >= 0 ? Measure(lines[above].Text, LyricSize, column, _ink, true).Width : 0;
                        double b = below < lines.Count ? Measure(lines[below].Text, LyricSize, column, _ink, true).Width : 0;
                        var width = Math.Min(column, Math.Max(a, b)) + RowInset(distance);
                        reveal *= CapsuleCardGesture.Ease(available, width, width + 6);
                        if (reveal <= 0) break;
                    }
                    inner = reveal;
                    double gap = DesktopCardLayoutPolicy.LyricOffset(distance);
                    double offset = gap - (distance == 1 ? 5 : 8) * (1 - reveal);
                    g.PushOpacity(RowOpacity(distance) * reveal);
                    if (above >= 0) DrawNeighbor(g, lines[above], center - offset, distance);
                    if (below < lines.Count) DrawNeighbor(g, lines[below], center + offset, distance);
                    g.Pop();
                }
            }
            if (room < column) g.Pop();
            if (_phase == 1 && _card._pull == null && _card.ResizeScaleBadge.Visibility != Visibility.Visible) DrawFeedback(g);
        }

        private static double UnboundedRtlOrigin(FormattedText text) =>
            text.FlowDirection == FlowDirection.RightToLeft && text.MaxTextWidth == 0 ? text.Width : 0;

        private void DrawCredits(DrawingContext g, string title, string artist)
        {
            const double y = DesktopCardLayoutPolicy.CreditY, width = DesktopCardLayoutPolicy.CreditWidth;
            double phase = CapsuleCardGesture.Ease(_phase, .83, .99);
            if (phase <= 0) return;
            var heading = Measure(title, 14, 0, _ink, true, active: true);
            var credit = Measure(artist, 12.5, 0, _accent, true);
            bool hasArtist = !string.IsNullOrWhiteSpace(artist);
            double span = heading.Width + (hasArtist ? credit.Width + 18 : 0);
            bool inline = span <= width;
            if (!inline)
            {
                heading = Measure(title, 13, width, _ink, true, active: true, single: true);
                credit = Measure(artist, 12, width, _accent, true, single: true);
                span = Math.Max(heading.Width, credit.Width);
            }
            double x = DesktopCardLayoutPolicy.CreditLeft(span);
            phase *= CapsuleCardGesture.Ease(_pose.Aperture.Right - x - span, 4, 22);
            g.PushOpacity(phase * .90);
            double top = inline || !hasArtist ? y - heading.Height / 2 : y - 9 - heading.Height / 2;
            g.DrawText(heading, new Point(x + UnboundedRtlOrigin(heading), top));
            if (hasArtist && inline)
            {
                g.DrawEllipse(_stone, null, new Point(x + heading.Width + 9, y), 1.5, 1.5);
                g.DrawText(credit, new Point(x + heading.Width + 18 + UnboundedRtlOrigin(credit), y - credit.Height / 2));
            }
            else if (hasArtist)
                g.DrawText(credit, new Point(x, y + 9 - credit.Height / 2));
            g.Pop();
        }

        private void DrawFeedback(DrawingContext g)
        {
            const double width = 172, baseline = DesktopCardLayoutPolicy.DeckStatusY, statusX = DesktopCardLayoutPolicy.SpindleX;
            if (_volumeUntil > Environment.TickCount64)
                Print(g, _volume + "%", statusX, baseline, 12, width, _accent);
            else if (_hover is Part.Previous or Part.Next)
                Print(g, Translations.Get(_hover == Part.Previous ? "Turntable.Previous" : "Turntable.Next"),
                    statusX, baseline, 12, width, _accent);
            else if (_hover == Part.Speed)
                Print(g, _card._deckFast ? "45 RPM" : "33⅓ RPM", statusX, baseline, 11.5, width, _accent);
            else if (Track.Duration > 0 && (_preview.HasValue || _hover is Part.Record or Part.Arm))
                Print(g, FormatClockSeconds((int)Seconds) + "   /   " + FormatClockSeconds((int)Track.Duration),
                    statusX, baseline, 12, width, _accent, .82);
        }

        // The brightened section of the machined lip is the actual target.
        // Keep the left/right cues on the stationary rim, never on the label.
        private void DrawGrooveCue(DrawingContext g, double r)
        {
            var part = _hit == Part.None ? _hover : _hit;
            if (part is not (Part.Previous or Part.Next or Part.Volume or Part.Record or Part.Arm)) return;
            double a = part == Part.Previous ? Math.PI : part == Part.Next ? 0 :
                part == Part.Volume ? -Math.PI / 2 : -Math.PI / 2 + Math.Tau * Ratio;
            double span = part is Part.Previous or Part.Next or Part.Volume ? .29 : .045;
            Point Edge(double theta) => new((r+2.8)*Math.Cos(theta), (r+2.8)*Math.Sin(theta));
            var segment = new StreamGeometry();
            using (var path = segment.Open())
            {
                path.BeginFigure(Edge(a-span), false, false);
                path.ArcTo(Edge(a+span), new Size(r+2.8,r+2.8), 0, false, SweepDirection.Clockwise, true, true);
            }
            segment.Freeze();
            g.DrawGeometry(null, Stroke(_accent, _hit == Part.None ? 1.7 : 2.6), segment);
        }

        private long _volumeUntil;
        private int _volume;
        internal async void ShowVolume(int percent)
        {
            _volume=percent;
            _volumeUntil=Environment.TickCount64+1100;
            InvalidateVisual();
            await Task.Delay(1120);
            if (IsVisible && _volumeUntil<=Environment.TickCount64) InvalidateVisual();
        }

        private static readonly Geometry Thumbtack = Icon("M-3,-5 H3 M-2,-5 V-1 L-4,2 H4 L2,-1 V-5 M0,2 V6");
        private static readonly Geometry Cross = Icon("M-3.8,-3.8 L3.8,3.8 M-3.8,3.8 L3.8,-3.8");

        private void BeginButton(DrawingContext g, Part part, double x, double y, double opacity = 1)
        {
            g.PushTransform(Cold(new TranslateTransform(x, y)));
            bool active = _hit == part || _hover == part;
            if (active)
            {
                g.PushOpacity(_hit == part ? .14 : .076);
                g.DrawEllipse(_ink, null, new Point(), 13, 13);
                g.Pop();
            }
            g.PushOpacity(active ? 1 : opacity);
        }

        private static void EndButton(DrawingContext g)
        {
            g.Pop();
            g.Pop();
        }

        private void DrawTransport(DrawingContext g)
        {
            if (_showHeader && IsMouseOver && !_near && _card._pull == null && _hit == Part.None)
            {
                BeginButton(g, Part.Style, HeaderX, HeaderY, .68);
                for (int i = -1; i <= 1; i++)
                    g.DrawEllipse(_ink, null, new Point(i * 4, 0), 1.08, 1.08);
                EndButton(g);
                BeginButton(g, Part.Top, HeaderX + HeaderStep, HeaderY, _card.Topmost ? .98 : .68);
                g.PushTransform(Cold(new RotateTransform(_card.Topmost ? 0 : 38)));
                g.DrawGeometry(null, Stroke(_card.Topmost ? _accent : _ink, 1.12), Thumbtack);
                g.Pop();
                EndButton(g);
                BeginButton(g, Part.Close, HeaderX + HeaderStep * 2, HeaderY, .68);
                g.DrawGeometry(null, Stroke(_ink, 1.22), Cross);
                EndButton(g);
            }
            if (_routeHint != null)
            {
                // Keep the destination above the lyric column, away from the
                // playback rail and from the cursor resting on the record.
                var hint = Translations.Get(_routeHint);
                var tone = _routeHint == "Turntable.Keep" ? _ink : _accent;
                Print(g, hint, 375, 216, 12, 216, tone, _routeHint == "Turntable.Keep" ? .74 : 1);
                var arrow = _routeHint switch
                {
                    "Turntable.Here" => -90, "Turntable.Left" => 180, "Turntable.Right" => 0, _ => 360
                };
                if (arrow != 360)
                {
                    var width = Measure(hint, 12, 216, tone, false).Width;
                    g.PushTransform(Cold(new TranslateTransform(375 - width / 2 - 13, 216)));
                    g.PushTransform(Cold(new RotateTransform(arrow)));
                    g.DrawLine(Stroke(tone, 1.25), new Point(-5, 0), new Point(4, 0));
                    g.DrawLine(Stroke(tone, 1.25), new Point(0,-4), new Point(4, 0));
                    g.DrawLine(Stroke(tone, 1.25), new Point(0, 4), new Point(4, 0));
                    g.Pop();
                    g.Pop();
                }
            }
        }
    }
}
