using System.Windows;
using System.Windows.Media;

namespace AFMediaBar.Components;

public sealed partial class CapsuleVolumeWaterOverlay
{
    private readonly Point[] _front = new Point[SurfaceSamples + 1];
    private readonly Point[] _rear = new Point[SurfaceSamples + 1];
    private readonly Point[] _bandTop = new Point[SurfaceSamples + 1];
    private readonly Point[] _bandBottom = new Point[SurfaceSamples + 1];
    private readonly double[] _slope = new double[SurfaceSamples + 1];
    private readonly double[] _reflection = new double[SurfaceSamples + 1];
    private readonly double[] _floorLight = new double[SurfaceSamples + 1];

    private void SampleWaterSurface(Rect rect, double levelY, double exposure, double radius)
    {
        bool top = levelY < rect.Top + rect.Height * 0.5;
        double edgeDistance = top ? levelY - rect.Top : rect.Bottom - levelY;
        (double Inset, double Reach) Contact(double? corner)
        {
            double r = corner.HasValue ? Math.Clamp(corner.Value - ShellInset, 0, radius) : radius;
            double dy = Math.Clamp(r - edgeDistance, 0, r);
            double reach = Math.Sqrt(r * r - dy * dy);
            return (r - reach, reach);
        }
        var leftWall = Contact(top ? _corners?.TopLeft : _corners?.BottomLeft);
        var rightWall = Contact(top ? _corners?.TopRight : _corners?.BottomRight);
        double motionHeight = Math.Min(rect.Height, rect.Width * 0.85);
        double halfSheet = Math.Clamp(radius * 0.072, 0.50, 1.85) * exposure;
        double wallLength = Math.Clamp(radius * 0.34, 2.0, 8.0);
        for (int i = 0; i <= SurfaceSamples; i++)
        {
            double u = (double)i / SurfaceSamples;
            double x = rect.Left + rect.Width * u;
            var (contactInset, capReach) = u < 0.5 ? leftWall : rightWall;
            double wallDistance = Math.Max(0.0, Math.Min(u, 1.0 - u) * rect.Width - contactInset);
            double capX = Math.Clamp(1.0 - wallDistance / Math.Max(0.01, capReach), 0.0, 1.0);
            double span = halfSheet * Math.Sqrt(1.0 - capX * capX);
            double meniscus = Math.Min(1.85, radius * 0.10) * exposure * Math.Exp(-wallDistance / wallLength);
            double frontLift = motionHeight * _physics.SampleSurfaceDisplacement(u);
            double rearLift = motionHeight * _physics.SampleSurfaceDisplacement(u, 1.0);
            double center = levelY - meniscus - (frontLift + rearLift) * 0.5;
            double halfWidth = Math.Clamp(span + (rearLift - frontLift) * 0.72, span * 0.18, span * 2.25);
            _front[i] = new Point(x, Math.Clamp(center + halfWidth, rect.Top, rect.Bottom));
            _rear[i] = new Point(x, Math.Clamp(center - halfWidth, rect.Top, rect.Bottom));
        }

        Array.Clear(_floorLight);
        double sampleWidth = rect.Width / SurfaceSamples;
        for (int i = 0; i <= SurfaceSamples; i++)
        {
            int left = Math.Max(0, i - 1);
            int right = Math.Min(SurfaceSamples, i + 1);
            double dx = (right - left) * sampleWidth;
            double slope = ((_front[right].Y - _front[left].Y) * 0.65
                + (_rear[right].Y - _rear[left].Y) * 0.35) / dx;
            _slope[i] = slope;
            double u = (double)i / SurfaceSamples;
            double across = (_front[i].Y - _rear[i].Y) / Math.Max(1.0, halfSheet * 2.0) - 1.0;
            _reflection[i] = WindowLight(u + 1.12 * slope + across * 0.085);

            // Project the incoming light to the rounded floor. Converging rays add at their
            // landing points; the caustic consequently follows the wave that cast it.
            double depth = rect.Bottom - _front[i].Y;
            double landing = i + depth * (0.23 - 1.65 * Math.Clamp(slope, -0.7, 0.7)) / sampleWidth;
            int bin = (int)Math.Floor(landing);
            double fraction = landing - bin;
            double light = 0.28 + 0.72 * WindowLight(u - slope * 0.22);
            if ((uint)bin <= SurfaceSamples)
                _floorLight[bin] += light * (1.0 - fraction);
            if ((uint)(bin + 1) <= SurfaceSamples)
                _floorLight[bin + 1] += light * fraction;
        }
    }

    // Two windows stay fixed in the room. A moving surface normal samples a different
    // part of them; there is no independent sweep clock or per-crest sparkle trigger.
    private static double WindowLight(double position)
    {
        double broad = (position - 0.53) / 0.135;
        double slim = (position - 0.82) / 0.043;
        return 0.84 * Math.Exp(-broad * broad) + 0.88 * Math.Exp(-slim * slim);
    }

    private void DrawRecedingFilm(DrawingContext dc, Rect rect, double fill)
    {
        double fall = (_physics.TrailingFill - fill) * rect.Height;
        if (fall < 0.24 || _palette.WetGlassVeil.A == 0)
            return;

        for (int i = 0; i <= SurfaceSamples; i++)
        {
            Point p = _rear[i];
            double cling = Math.Clamp(0.75 + _slope[i] * 1.7 + _reflection[i] * 0.20, 0.36, 1.22);
            _bandTop[i] = new Point(p.X, Math.Max(rect.Top, p.Y - fall * cling));
        }
        var veil = new LinearGradientBrush(Colors.Transparent, _palette.WetGlassVeil, 90.0)
        {
            Opacity = Math.Clamp(fall / 3.0, 0.0, 0.82)
        };
        veil.Freeze();
        dc.DrawGeometry(veil, null, BuildSeamlessRibbonGeometry(_bandTop, _rear));
    }

    private void DrawShallowWallReflection(DrawingContext dc, Rect rect, double fill)
    {
        double shallow = SmoothStep(fill / 0.065) * (1.0 - SmoothStep((fill - 0.13) / 0.18));
        if (shallow <= 0.001 || _palette.CausticLight.A == 0)
            return;

        // At low volume the water may only be three DIPs deep. Its grazing reflection
        // reaches the dry inner wall above the contact line while the fill stays accurate.
        var mask = HorizontalGradient(rect);
        double reach = Math.Min(rect.Height, rect.Width) * (0.07 + 0.10 * _physics.SloshEnergy);
        for (int i = 0; i <= SurfaceSamples; i++)
        {
            double light = _reflection[i];
            double lift = reach * (0.22 + light) * (1.0 + 0.34 * Math.Tanh(_slope[i] * 8.0));
            _bandTop[i] = new Point(_rear[i].X, _rear[i].Y - lift);
            if (i % 3 == 0)
                mask.GradientStops.Add(new GradientStop(ScaleAlpha(Colors.White,
                    shallow * (0.16 + 0.76 * light) * ReadoutLightGain(rect, i)), (double)i / SurfaceSamples));
        }
        mask.Freeze();
        Color ink = _palette.IsDarkSurface ? _palette.CausticFloorBounce : _palette.BackSurfaceRim;
        var reflection = new LinearGradientBrush(ScaleAlpha(ink, 0), ScaleAlpha(ink, 0.58), 90.0);
        reflection.Freeze();
        dc.PushOpacityMask(mask);
        dc.DrawGeometry(reflection, null, BuildSeamlessRibbonGeometry(_bandTop, _rear));
        dc.Pop();
    }

    private void DrawTransmittedWater(DrawingContext dc, Rect rect, double radius, double levelY, double fill, double exposure)
    {
        double top = _rear.Min(p => p.Y);
        double depth = rect.Bottom - top;
        if (depth < 0.01)
            return;

        var body = new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            StartPoint = new Point(0, top),
            EndPoint = new Point(0, rect.Bottom),
            GradientStops = _cachedTransmittedWaterStops!
        };
        body.Freeze();
        dc.DrawRectangle(body, null, new Rect(rect.Left, top, rect.Width, depth));
        if (_palette.CausticLight.A == 0)
            return;

        // A narrow, shaded fold just below the front meniscus reveals the thickness of the surface.
        if (exposure > 0.001)
        {
            var underside = HorizontalGradient(rect);
            for (int i = 0; i <= SurfaceSamples; i++)
            {
                Point p = _front[i];
                double localDepth = rect.Bottom - p.Y;
                double reflection = _reflection[i];
                double thickness = Math.Min(localDepth, Math.Min(radius * 0.24, 4.4)
                    * (0.32 + 0.65 * reflection + 0.28 * Math.Tanh(_slope[i] * 7.0))) * exposure;
                _bandBottom[i] = new Point(p.X, p.Y + thickness);
                if (i % 3 == 0)
                {
                    double gain = ReadoutLightGain(rect, i);
                    underside.GradientStops.Add(new GradientStop(ScaleAlpha(_palette.MeniscusInternalShadow,
                        (0.04 + 0.15 * reflection) * gain * exposure), (double)i / SurfaceSamples));
                }
            }
            underside.Freeze();
            dc.DrawGeometry(underside, null, BuildSeamlessRibbonGeometry(_front, _bandBottom));
        }

        DrawFloorCaustics(dc, rect, radius, fill, depth);

        Color capTint = ScaleAlpha(_palette.CausticFloorBounce, 0.15 * SmoothStep(fill / 0.20));
        if (rect.Height > rect.Width)
        {
            double cx = rect.Left + rect.Width / 2;
            DrawCapRefraction(dc, new Point(cx, rect.Bottom - radius * .23),
                rect.Width * .39, Math.Min(radius * .78, depth * .63), capTint);
            if (levelY < rect.Top + radius)
                DrawCapRefraction(dc, new Point(cx, rect.Top + radius * .23),
                    rect.Width * .39, radius * .78, capTint);
        }
        else
        {
            double relativeY = Math.Clamp(levelY - rect.Top, 0.0, rect.Height);
            double wetCapY = rect.Top + relativeY + (rect.Height - relativeY) * 0.56;
            DrawCapRefraction(dc, new Point(rect.Left + radius * 0.23, wetCapY),
                radius * 0.78, Math.Min(radius, depth * 0.63), capTint);
            DrawCapRefraction(dc, new Point(rect.Right - radius * 0.23, wetCapY),
                radius * 0.78, Math.Min(radius, depth * 0.63), capTint);
        }

        if (_physics.FullBoundaryPulse > 0.01)
        {
            // A full vessel catches a brief stationary glint at its crown.
            var center = new Point(rect.Left + rect.Width * 0.61, rect.Top + 0.7);
            DrawCapRefraction(dc, center, rect.Width * 0.23, Math.Max(1.0, radius * 0.30),
                ScaleAlpha(_palette.CausticLight, 0.48 * _physics.FullBoundaryPulse));
        }
    }

    private void DrawFloorCaustics(DrawingContext dc, Rect rect, double radius, double fill, double depth)
    {
        // Concentrated rays leave small pools of light on the curved floor. A soft
        // vertical falloff keeps the contact line at the top of the water distinct.
        var distribution = HorizontalGradient(rect);
        for (int i = 0; i <= SurfaceSamples; i += 3)
        {
            double light = 0.25 * _floorLight[Math.Max(0, i - 1)] + 0.50 * _floorLight[i]
                + 0.25 * _floorLight[Math.Min(SurfaceSamples, i + 1)];
            double focus = SmoothStep((light - 0.45) / 0.85);
            double strength = focus * ReadoutLightGain(rect, i);
            distribution.GradientStops.Add(new GradientStop(ScaleAlpha(Colors.White, strength), (double)i / SurfaceSamples));
        }
        distribution.Freeze();

        double reach = Math.Min(depth * 0.56, radius * 0.52);
        var floor = new Rect(rect.Left, rect.Bottom - reach, rect.Width, reach);
        Color tint = _palette.CausticFloorBounce;
        double energy = 0.66 + 0.34 * Math.Min(1.0, _physics.SloshEnergy);
        double peak = (_palette.IsDarkSurface ? 0.13 : 0.25) * SmoothStep(fill / 0.14) * energy;
        var bounce = new LinearGradientBrush { StartPoint = new Point(0.5, 0), EndPoint = new Point(0.5, 1) };
        bounce.GradientStops.Add(new GradientStop(ScaleAlpha(tint, 0), 0.0));
        bounce.GradientStops.Add(new GradientStop(ScaleAlpha(tint, peak * 0.22), 0.34));
        bounce.GradientStops.Add(new GradientStop(ScaleAlpha(tint, peak), 0.72));
        bounce.GradientStops.Add(new GradientStop(ScaleAlpha(tint, peak * 0.36), 1.0));
        bounce.Freeze();
        dc.PushOpacityMask(distribution);
        dc.DrawRectangle(bounce, null, floor);
        dc.Pop();
    }

    private void DrawWaterSurface(DrawingContext dc, Rect rect, double exposure)
    {
        var sheet = HorizontalGradient(rect);
        var edge = HorizontalGradient(rect);
        var glint = HorizontalGradient(rect);
        var lip = HorizontalGradient(rect);
        for (int i = 0; i <= SurfaceSamples; i++)
        {
            Point front = _front[i];
            double span = front.Y - _rear[i].Y;
            double reflection = _reflection[i];
            double position = 0.28 + 0.12 * Math.Tanh(_slope[i] * 8.0);
            _bandTop[i] = new Point(front.X, _rear[i].Y + span * position);
            _bandBottom[i] = new Point(front.X, _bandTop[i].Y + span * (0.08 + 0.20 * reflection));
            if (i % 3 != 0)
                continue;

            double u = (double)i / SurfaceSamples;
            double gain = ReadoutLightGain(rect, i) * exposure;
            sheet.GradientStops.Add(new GradientStop(ScaleAlpha(_palette.MeniscusHighlight,
                gain * (0.035 + 0.43 * reflection)), u));
            edge.GradientStops.Add(new GradientStop(ScaleAlpha(_palette.MeniscusHighlight,
                gain * (0.15 + 0.85 * reflection)), u));
            glint.GradientStops.Add(new GradientStop(ScaleAlpha(_palette.MeniscusHighlight,
                gain * reflection * reflection * 0.88), u));
            lip.GradientStops.Add(new GradientStop(ScaleAlpha(_palette.MeniscusInternalShadow,
                gain * (_palette.IsDarkSurface ? 0.36 : 0.63) * (0.50 + 0.50 * reflection)), u));
        }
        sheet.Freeze();
        edge.Freeze();
        glint.Freeze();
        lip.Freeze();
        var surface = BuildSeamlessRibbonGeometry(_rear, _front);
        var baseFill = new SolidColorBrush(ScaleAlpha(_palette.BackSurfaceFill, exposure * 0.62));
        baseFill.Freeze();
        dc.DrawGeometry(baseFill, null, surface);
        dc.DrawGeometry(sheet, null, surface);
        dc.DrawGeometry(glint, null, BuildSeamlessRibbonGeometry(_bandTop, _bandBottom));

        dc.DrawGeometry(null, OpticalPen(CreateHorizontalTaperedBrush(_palette.BackSurfaceRim, 0.48 * exposure), 0.62),
            BuildCurveGeometry(_rear));
        var frontCurve = BuildCurveGeometry(_front);
        dc.PushTransform(Frozen(new TranslateTransform(0, 0.78)));
        dc.DrawGeometry(null, OpticalPen(lip, 1.22), frontCurve);
        dc.Pop();
        dc.DrawGeometry(null, OpticalPen(edge, 0.93), frontCurve);
    }

    private static double ReadoutLightGain(Rect rect, int sample)
    {
        if (rect.Height > rect.Width)
            return 1.0;
        double x = rect.Width * sample / SurfaceSamples;
        return 0.40 + 0.60 * SmoothStep((x - 57.0) / 56.0);
    }

    private static LinearGradientBrush HorizontalGradient(Rect rect) => new()
    {
        MappingMode = BrushMappingMode.Absolute,
        StartPoint = new Point(rect.Left, 0),
        EndPoint = new Point(rect.Right, 0)
    };

    private static Pen OpticalPen(Brush brush, double width)
    {
        var pen = new Pen(brush, width) { LineJoin = PenLineJoin.Round };
        pen.Freeze();
        return pen;
    }
}
