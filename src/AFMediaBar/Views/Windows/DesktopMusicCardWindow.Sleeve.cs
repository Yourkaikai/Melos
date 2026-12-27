using System.Windows.Media;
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
    private sealed partial class DeckFace
    {
        private const double PressRadius = 101;
        private const double Slant = .30;
        private const double Cut = 93.5 / 125;
        private static readonly Point RailHead = SleeveCue.Head, RailFoot = SleeveCue.Foot;
        private readonly StreamGeometry _paper = new(), _disc = new();
        private readonly EllipseGeometry _print = new();
        private readonly RotateTransform _turn = new(0, Hub.X, Hub.Y);
        private readonly ScaleTransform _paperSlide = new(1,1,212,155);
        private static readonly Typeface ArtistFace = new(new FontFamily("Georgia, SimSun, Microsoft YaHei UI"),
            FontStyles.Italic,FontWeights.Normal,FontStretches.Normal);
        private readonly RectangleGeometry _reading = new();
        private readonly RectangleGeometry _sung = new();
        private readonly Pen _trackLine = Stroke(Ink(Color.FromArgb(95,191,190,201)), .88);
        private double _radius, _fold;
        private ImageSource? _pressedImage;
        private SleevePress? _pressed;
        private CancellationTokenSource? _pressWork;
        private Brush _collar = Brushes.Black, _lightInk = Brushes.White;
        private Brush? _shade, _lastInk;
        private Pen? _needle, _activeNeedle;

        internal void DetachPress()
        {
            _pressWork?.Cancel();
            _pressWork = null;
            _pressedImage = null;
            _pressed = null;
        }

        private async void PressAlbum()
        {
            DetachPress();
            _shade = null;
            _pressedImage = _label;
            if (_label is not BitmapSource { IsFrozen: true, PixelWidth: > 0, PixelHeight: > 0 } art) return;
            using var request = new CancellationTokenSource();
            _pressWork = request;
            try
            {
                var token = request.Token;
                var texture = await Task.Run(() => SleevePress.Make(art, token), token);
                if (_pressWork != request || _card._isClosing || _label != art) return;
                _pressed = texture;
                _shade = null;
                InvalidateVisual();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { AppLogService.Current?.Info("DesktopCard", ex.Message); }
            finally { if (_pressWork == request) _pressWork = null; }
        }

        private void SleevePigment()
        {
            if (_pressedImage != _label) PressAlbum();
            if (_shade != null && _lastInk == _ink) return;
            _lastInk = _ink;
            var bloom = _pressed?.Bloom ?? _tint ?? Colors.Silver;
            var dark = _pressed?.Deep ?? Color.FromRgb(17, 20, 26);
            var color = _pale ? Mix(bloom,Colors.White,.84) : Mix(dark,bloom,.026);
            _shade = Cold(new LinearGradientBrush
            {
                StartPoint = new Point(0,0), EndPoint = new Point(1,0),
                GradientStops = { new(Alpha(color,252),0),new(Alpha(color,232),.34),
                    new(Alpha(color,_pale ? (byte)206 : (byte)192),.76), new(Alpha(color,126),1) }
            });
            _collar = Ink(_pressed?.Collar ?? Color.FromRgb(25,24,32));
            _lightInk = Ink(_pale ? Mix(bloom,Colors.Black,.66) : Mix(bloom,Colors.White,.44));
            if (SystemParameters.HighContrast)
                _lightInk = SystemColors.WindowTextBrush;
            else if (_card._appliedVisualTheme != PlayerVisualTheme.Default)
                _lightInk = Ink(ReadableTurntableInk(((SolidColorBrush)_lightInk).Color, _card._activeColorField.FieldMid));
            _needle = Stroke(_lightInk,1.33);
            _activeNeedle = Stroke(_lightInk,2.1);
        }

        // The cut and the sleeve share a normal. While pulling, the chord
        // travels inwards from the tangent. The aperture grows from the chord,
        // so the disc never changes pivot and reversing uses the identical path.
        internal void EnsureSleeve()
        {
            double vinyl = CapsuleCardGesture.Ease(_phase, 0, .42);
            double radius = _radius = _pose.Radius * (1 + vinyl * (PressRadius/97 - 1));
            double phi = Math.Atan(Slant);
            double chord = CapsuleCardGesture.Ease(_phase,.29,.69);
            double theta = Math.Acos(1 - chord*(1-Cut*Math.Cos(phi)));
            double inset = Math.Min(.064, theta*.36);
            double u = phi-theta, v = phi+theta;
            Point Arc(double a, double offset = 0) => new(Hub.X+radius*(Math.Cos(a)-Math.Sin(phi)*offset),
                Hub.Y+radius*(Math.Sin(a)+Math.Cos(phi)*offset));
            double left = Hub.X + radius*Math.Cos(theta)/Math.Cos(phi) + 6.8;
            double scale = _fold = Math.Clamp((_pose.Aperture.Right-7.8-left)/(Hub.X+525*.808-left),0,1);
            Point P(double x, double y) => new(left+(x-246.85)*.808*scale,Hub.Y+(y-143)*.808*scale);
            void Panel(StreamGeometryContext s)
            {
                if (scale < .001) return;
                s.BeginFigure(P(318,10),true,true);
                s.LineTo(P(536,10),true,true);
                s.BezierTo(P(610,10),P(669,69),P(669,143),true,true);
                s.BezierTo(P(669,217),P(610,276),P(536,276),true,true);
                s.LineTo(P(241,276),true,true);
                s.QuadraticBezierTo(P(207,276),P(216,246),true,true);
                s.LineTo(P(279,36),true,true);
                s.QuadraticBezierTo(P(286.8,10),P(318,10),true,true);
            }
            void Disc(StreamGeometryContext path)
            {
                var size = new Size(radius,radius);
                var first = Arc(u-inset);
                path.BeginFigure(first,true,true);
                if (theta < .0001)
                    path.ArcTo(Arc(u+Math.PI),size,0,false,SweepDirection.Clockwise,true,true);
                else
                {
                    path.QuadraticBezierTo(Arc(u),Arc(u,inset),true,true);
                    path.LineTo(Arc(v,-inset),true,true);
                    path.QuadraticBezierTo(Arc(v),Arc(v+inset),true,true);
                }
                path.ArcTo(first,size,0,theta >= .0001,SweepDirection.Clockwise,true,true);
            }
            using (var path = _opening.Open())
            {
                Disc(path);
                Panel(path);
            }
            using (var disc = _disc.Open()) Disc(disc);
            using (var paper = _paper.Open()) Panel(paper);
            _print.Center = Hub;
            _print.RadiusX = _print.RadiusY = radius*(1-.328*vinyl);
            if (_card.CardSurface.Clip != _opening) _card.CardSurface.Clip = _opening;
        }

        private void DrawSleeve(DrawingContext g)
        {
            SleevePigment();
            double r = _radius;
            g.DrawRectangle(Brushes.Transparent,null,new Rect(0,0,Width,Height));
            g.PushClip(_disc);
            g.DrawEllipse(_collar,null,Hub,r,r);
            if (_pressed != null)
                g.DrawImage(_pressed.Vinyl,new Rect(Hub.X-r,Hub.Y-r,2*r,2*r));
            else if (_phase > 0)
                g.DrawImage(Plate.Vinyl,new Rect(Hub.X-r,Hub.Y-r,2*r,2*r));
            g.DrawEllipse(_collar,null,Hub,r*.716,r*.716);
            if (_art != null)
            {
                _turn.Angle = _hit == Part.Record ? _total * 180/Math.PI : CoverAngle;
                g.PushTransform(_turn);
                g.DrawGeometry(_art,null,_print);
                g.Pop();
            }
            else
            {
                g.DrawGeometry(_bed,null,_print);
                g.DrawEllipse(_stone,null,Hub,r*.038,r*.038);
            }
            g.Pop();
            if (_fold <= .001) return;
            g.PushClip(_paper);
            if (SystemParameters.HighContrast)
                g.DrawGeometry(SystemColors.WindowBrush, null, _paper);
            else if (_card._desktopAppearance.Material is DesktopCardMaterial.FollowPanel or DesktopCardMaterial.AlbumColor &&
                _card._appliedVisualTheme == PlayerVisualTheme.Default && _art != null)
            {
                g.DrawRectangle(_art,null,new Rect(59,32,494,494));
                g.DrawRectangle(_shade,null,new Rect(180,40,376,230));
            }
            if (_fold > .46)
            {
                g.PushOpacity(CapsuleCardGesture.Ease(_fold,.46,.91));
                _paperSlide.ScaleX = _paperSlide.ScaleY = _fold;
                g.PushTransform(_paperSlide);
                DrawSleeveType(g);
                g.Pop();
                g.Pop();
            }
            if (_fold > .96)
            {
                g.PushOpacity(CapsuleCardGesture.Ease(_fold,.96,1));
                if (Track.Duration > .1)
                {
                    Point point = RailHead + (RailFoot-RailHead)*Ratio;
                    bool active = _hit == Part.Rail || _hover == Part.Rail;
                    g.DrawLine(_trackLine,RailHead,RailFoot);
                    g.DrawLine(active ? _activeNeedle : _needle,RailHead,point);
                    g.PushOpacity(active ? .26 : .14);
                    g.DrawEllipse(_lightInk,null,point,active ? 9 : 6,active ? 9 : 6);
                    g.Pop();
                    g.DrawEllipse(_lightInk,null,point,active ? 4.1 : 3,active ? 4.1 : 3);
                    g.DrawEllipse(_ink,null,point,1.18,1.18);
                }
                DrawTransport(g);
                g.Pop();
            }
            g.Pop();
            g.DrawGeometry(null,_fine,_paper);
        }

        private void DrawSleeveType(DrawingContext g)
        {
            void Write(FormattedText text, double x, double y) =>
                g.DrawText(text,new Point(x + UnboundedRtlOrigin(text),y-text.Height/2));
            var lines = _card._lyricsVisible ? Track.Lyrics?.Document.Lines : null;
            int index = lines is { Count: > 0 } ? LyricLineIndexPolicy.FindIndex(lines, Seconds) : -1;
            FollowVerse(lines,index);
            bool hasLines = lines is { Count: > 0 };
            var title = string.IsNullOrWhiteSpace(Track.Title) ? Translations.Get("Panel.FullPanel.NoMedia") : Track.Title;
            var artist = Track.Artist ?? "";
            bool header = _showHeader && IsMouseOver && _card._pull == null && _hit == Part.None;
            if (_preview != null || _hover == Part.Rail || _volumeUntil > Environment.TickCount64)
            {
                var feedback = _volumeUntil > Environment.TickCount64 ? _volume + "%" :
                    FormatClockSeconds((int)Seconds) + "    /    " + FormatClockSeconds((int)Track.Duration);
                Write(Measure(feedback,13,0,_lightInk,false),278,82);
            }
            else if (hasLines)
            {
                double span = header ? 100 : 214;
                var heading = Measure(title,12,0,_ink,false);
                var credit = Measure(artist,12,0,_lightInk,true);
                if (!header && heading.Width+credit.Width+7 < span)
                {
                    Write(heading,278,80);
                    Write(credit,285+heading.Width,80);
                }
                else
                {
                    Write(Measure(title,12,span-14,_ink,true,single:true),278,artist.Length==0 ? 80 : 70);
                    Write(Measure(artist,12,span,_lightInk,true,single:true),274,87);
                }
            }
            if (!hasLines)
            {
                Write(Measure(title,20,251,_ink,true),256,144);
                Write(Measure(artist,14,245,_lightInk,true,single:true),242,190);
                return;
            }

            bool prelude = index < 0;
            index = Math.Max(0,index);
            double travel = CapsuleCardGesture.Ease(_rowTravel,0,1);
            var language = LyricLanguagePresentationPolicy.OutsideCapsule(SettingsManager.Current.LyricsLanguageMode);
            // Adjacent phrases travel parallel to the seam. Keep a constant
            // reading baseline when the line changes length or has a translation.
            for (int i = Math.Max(0,index-2); i <= Math.Min(lines!.Count-1,index+1); i++)
            {
                var line = lines[i];
                var words = LyricLanguagePresentationPolicy.ResolveLine(line,language);
                string phrase = words.PrimaryText.Length > 0 ? words.PrimaryText : "♪";
                double delta = i-index+travel;
                if (Math.Abs(delta)>=2 || delta>0 && _routeHint!=null) continue;
                double strength = Math.Max(0,1-Math.Abs(delta));
                double y = 160+delta*46;
                if ((i == index-2 && travel < .62) || (delta > 1 && travel > .62)) continue;
                double x = 255-(y-157)*Slant;
                double width = 228;
                if (i!=index || prelude)
                {
                    double opacity = (.74+.26*strength)*Math.Min(1,2-Math.Abs(delta));
                    if (delta > 1) opacity *= 1-CapsuleCardGesture.Ease(travel,0,.62);
                    if (i == index-2) opacity *= CapsuleCardGesture.Ease(travel,.62,1);
                    g.PushOpacity(opacity);
                    var neighbor = Measure(phrase,15,width,_ink,true,single:true);
                    double size = 1+.13*strength;
                    g.PushTransform(Cold(new ScaleTransform(size,size,x,y)));
                    Write(neighbor,x,y);
                    g.Pop();
                    g.Pop();
                    continue;
                }
                const double range = 254;
                var lead = Measure(phrase,25,range,_ink,true,active:true);
                var progress = LyricHighlightPolicy.ResolveProgress(line,Seconds) ?? 0;
                var translation = words.SecondaryText;
                bool wrapped = lead.Height > 36;
                bool showTranslation = !wrapped && !string.IsNullOrWhiteSpace(translation);
                if (showTranslation) y -= 6;
                g.PushTransform(Cold(new ScaleTransform(.78+.22*strength,.78+.22*strength,x,y)));
                double offset = 0;
                if (wrapped && lead.Height>42.1)
                {
                    lead = Measure(phrase,16,0,_ink,true,active:true);
                    offset = Components.LyricScrollViewport.DirectedOffset(lead.Width,range,progress,
                        DesktopMotion.UseContinuousMotion && !SystemParameters.HighContrast, lead.FlowDirection == FlowDirection.RightToLeft);
                }
                _reading.Rect = new Rect(x-2,y-25,range+4,50);
                g.PushClip(_reading);
                Write(lead,x-offset,y);
                if (!wrapped && progress is > 0 and < 1 && SettingsManager.Current.LyricsSyllableHighlightEnabled &&
                    Track.Lyrics?.Document.SyncType != LyricsSyncType.Unsynced && !prelude &&
                    !SystemParameters.HighContrast && words.TimingLine != null)
                {
                    double start = Components.KineticLyricPresenter.UseRtlShaping(phrase) ? range - lead.Width * progress : 0;
                    _sung.Rect = new Rect(x-2+start,y-25,lead.Width*progress+2,50);
                    g.PushClip(_sung);
                    Write(Measure(phrase,25,range,_lightInk,true,active:true),x,y);
                    g.Pop();
                }
                g.Pop();
                if (showTranslation)
                {
                    g.PushOpacity((SystemParameters.HighContrast || _card._appliedVisualTheme != PlayerVisualTheme.Default ? 1 : .83) * strength);
                    Write(Measure(translation!,13,range,_lightInk,true,single:true),x-7,y+23);
                    g.Pop();
                }
                g.Pop();
            }
        }
    }
}
