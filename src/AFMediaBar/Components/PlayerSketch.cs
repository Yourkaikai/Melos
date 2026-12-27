using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace AFMediaBar.Components;

internal enum PlayerSketchKind
{
    Lyrics, Panorama, Sleeve, Desktop, Transparent, FrostedGlass, AlbumColor, SolidColor,
    Auto, VelvetFilaments, FrostedCadence, Dots, Off, Info, Transport, Volume
}

/// <summary>小尺寸矢量示意图，文字、焦点和操作均交给原生控件。/ Vector previews for the native selectors and menu items.</summary>
internal sealed class PlayerSketch : FrameworkElement
{
    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(
        nameof(Kind), typeof(PlayerSketchKind), typeof(PlayerSketch),
        new FrameworkPropertyMetadata(PlayerSketchKind.Lyrics, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public PlayerSketchKind Kind
    {
        get => (PlayerSketchKind)GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }

    private static readonly Geometry Play = Shape("M-2,-4 L4,0 -2,4 Z");
    private static readonly Geometry Back = Shape("M3,-3 L-2,0 3,3 Z M-3,-3 L-2,-3 -2,3 -3,3 Z");
    private static readonly Geometry Next = Shape("M-3,-3 L2,0 -3,3 Z M2,-3 L3,-3 3,3 2,3 Z");
    private static readonly Geometry Ridge = Shape("M0,19 C9,17 15,6 26,11 C38,17 42,0 64,2 L64,30 0,30 Z");
    private static readonly Geometry Wave = Shape("M-19,0 C-15,0 -14,-4 -11,-4 S-7,7 -3,7 S1,-7 5,-7 S9,3 12,3 S15,0 19,0");
    private static readonly Geometry Auto = Shape("M-4,-8 Q-3,-1 3,0 Q-3,1 -4,8 Q-5,1 -11,0 Q-5,-1 -4,-8 M7,-9 L8,-5 12,-4 8,-3 7,1 6,-3 2,-4 6,-5 Z");
    private static readonly Geometry Speaker = Shape("M-20,-2 H-17 L-13,-6 V6 L-17,2 H-20 Z");

    private static Geometry Shape(string data)
    {
        var path = Geometry.Parse(data);
        path.Freeze();
        return path;
    }

    private bool IsCard => Kind is PlayerSketchKind.Lyrics or PlayerSketchKind.Panorama or
        PlayerSketchKind.Sleeve or PlayerSketchKind.Desktop;

    protected override Size MeasureOverride(Size availableSize) => new(
        Math.Min(availableSize.Width, IsCard ? 80 : 46),
        Math.Min(availableSize.Height, IsCard ? 49 : 21));

    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth <= 0 || ActualHeight <= 0) return;
        var ink = TextElement.GetForeground(this);
        var pen = new Pen(ink, 1.35) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        if (ink.IsFrozen) pen.Freeze();
        double scale = IsCard
            ? Math.Min(ActualWidth / 80, ActualHeight / 48)
            : Math.Min(ActualWidth / 46, ActualHeight / 22);
        dc.PushTransform(FrozenDrawing.Value(new TranslateTransform(ActualWidth / 2, ActualHeight / 2)));
        dc.PushTransform(FrozenDrawing.Value(new ScaleTransform(scale, scale)));

        void Fill(double x, double y, double w, double h, double radius, double alpha)
        {
            dc.PushOpacity(alpha);
            dc.DrawRoundedRectangle(ink, null, new Rect(x, y, w, h), radius, radius);
            dc.Pop();
        }

        void Record(double x, double y, double radius)
        {
            var center = new Point(x, y);
            dc.PushOpacity(0.36);
            dc.DrawEllipse(null, pen, center, radius, radius);
            dc.Pop();
            dc.PushOpacity(0.17);
            for (double r = radius - 3; r > radius * 0.4; r -= 3)
                dc.DrawEllipse(null, pen, center, r, r);
            dc.Pop();
            dc.DrawEllipse(null, pen, center, radius * 0.28, radius * 0.28);
            dc.DrawEllipse(ink, null, center, 1, 1);
        }

        void Transport(double x, double y)
        {
            dc.PushTransform(FrozenDrawing.Value(new TranslateTransform(x, y)));
            dc.DrawGeometry(ink, null, Play);
            dc.PushTransform(FrozenDrawing.Value(new TranslateTransform(-13, 0)));
            dc.DrawGeometry(ink, null, Back);
            dc.Pop();
            dc.PushTransform(FrozenDrawing.Value(new TranslateTransform(13, 0)));
            dc.DrawGeometry(ink, null, Next);
            dc.Pop();
            dc.Pop();
        }

        switch (Kind)
        {
            case PlayerSketchKind.Lyrics:
                Fill(-37, -20, 74, 40, 6, 0.1);
                Record(-20, 0, 12);
                Fill(0, -10, 22, 2, 1, 0.4);
                Fill(0, -5, 30, 2.8, 1, 1);
                Fill(0, 1, 16, 2, 1, 0.4);
                Fill(0, 9, 29, 1.6, 0.8, 0.25);
                Fill(0, 9, 10, 1.6, 0.8, 1);
                break;
            case PlayerSketchKind.Panorama:
                dc.PushClip(FrozenDrawing.Value(new RectangleGeometry(new Rect(-36, -16, 72, 32), 5, 5)));
                Fill(-36, -16, 72, 32, 0, 0.1);
                dc.PushTransform(FrozenDrawing.Value(new TranslateTransform(-36, -14)));
                dc.PushTransform(FrozenDrawing.Value(new ScaleTransform(1.15, 1)));
                dc.PushOpacity(0.19);
                dc.DrawGeometry(ink, null, Ridge);
                dc.Pop();
                dc.Pop();
                dc.Pop();
                dc.DrawEllipse(ink, null, new Point(-22, -6), 3, 3);
                Fill(-29, 7, 59, 1.5, 0.75, 0.35);
                Fill(-29, 7, 20, 1.5, 0.75, 1);
                dc.Pop();
                break;
            case PlayerSketchKind.Sleeve:
                Fill(-21, -21, 42, 42, 6, 0.12);
                Record(0, -2, 14);
                Fill(-11, 15, 22, 1.8, 0.9, 0.8);
                break;
            case PlayerSketchKind.Desktop:
                dc.DrawRoundedRectangle(null, pen, new Rect(-30, -20, 60, 35), 4, 4);
                Fill(-5, 15, 10, 5, 0, 0.55);
                Fill(-13, 19, 26, 2, 1, 1);
                Fill(-23, -13, 36, 21, 3, 0.17);
                dc.DrawEllipse(ink, null, new Point(-15, -2.5), 4, 4);
                Fill(-7, -5, 15, 2, 1, 1);
                Fill(-7, -1, 10, 2, 1, 0.55);
                break;
            case PlayerSketchKind.Transparent:
            case PlayerSketchKind.FrostedGlass:
            case PlayerSketchKind.AlbumColor:
            case PlayerSketchKind.SolidColor:
                var pill = new Rect(-20, -8, 40, 16);
                dc.PushOpacity(0.5);
                dc.DrawRoundedRectangle(null, pen, pill, 8, 8);
                dc.Pop();
                if (Kind == PlayerSketchKind.AlbumColor)
                {
                    dc.PushClip(FrozenDrawing.Value(new RectangleGeometry(pill, 8, 8)));
                    for (int i = 0; i < 3; i++)
                    {
                        dc.PushOpacity(0.26);
                        dc.DrawEllipse(ink, null, new Point(-14, 6), 11 + i * 8, 13 + i * 4);
                        dc.Pop();
                    }
                    dc.Pop();
                }
                else if (Kind != PlayerSketchKind.Transparent)
                    Fill(-20, -8, 40, 16, 8, Kind == PlayerSketchKind.FrostedGlass ? 0.2 : 0.63);
                dc.DrawEllipse(ink, null, new Point(-12, 0), 3.5, 3.5);
                Fill(-5, -1, 18, 2, 1, 1);
                break;
            case PlayerSketchKind.Auto:
                dc.DrawGeometry(ink, null, Auto);
                break;
            case PlayerSketchKind.VelvetFilaments:
                ReadOnlySpan<int> heights = [3, 6, 4, 9, 5, 7, 3, 5, 2];
                for (int i = 0; i < heights.Length; i++)
                    Fill(-17 + 4 * i, -heights[i], 2, 2 * heights[i], 1, 1);
                break;
            case PlayerSketchKind.FrostedCadence:
                dc.DrawGeometry(null, pen, Wave);
                break;
            case PlayerSketchKind.Dots:
                for (int i = 0; i < 3; i++) Fill(-11 + 9 * i, -2, 4, 4, 2, 1 - i * 0.25);
                break;
            case PlayerSketchKind.Off:
                dc.DrawEllipse(null, pen, new Point(), 7, 7);
                dc.DrawLine(pen, new Point(-5, 5), new Point(5, -5));
                break;
            case PlayerSketchKind.Info:
                Record(-12, 0, 8);
                Fill(1, -3, 19, 2, 1, 1);
                Fill(1, 2, 12, 2, 1, 0.5);
                break;
            case PlayerSketchKind.Transport:
                Transport(0, 0);
                break;
            case PlayerSketchKind.Volume:
                dc.DrawGeometry(ink, null, Speaker);
                Fill(-9, -1, 29, 2, 1, 0.25);
                Fill(-9, -1, 17, 2, 1, 1);
                dc.DrawEllipse(ink, null, new Point(8, 0), 3, 3);
                break;
        }
        dc.Pop();
        dc.Pop();
    }
}
