using System.Windows;
using System.Windows.Media;

namespace AFMediaBar.Components;

/// <summary>随主题绘制卡片的封面和歌词位置。 / Theme-aware miniature of the cover, lyrics and controls.</summary>
public sealed class CardLayoutGlyph : FrameworkElement
{
    public string Layout { get; set; } = string.Empty;

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var ink = (Brush)GetValue(System.Windows.Documents.TextElement.ForegroundProperty);
        bool portrait = Layout == "PortraitVinyl";
        bool square = Layout is "Square" or "SquareSleeve";
        bool strip = Layout == "MinimalLyricBar";
        bool wide = Layout == "Wide";
        bool record = Layout is "LandscapeVinyl" or "Turntable";
        double width = portrait ? 32 : square ? 39 : 78;
        double height = strip ? 20 : record ? 25 : wide ? 31 : 41;
        double scale = Math.Min(1, Math.Min(ActualHeight / height, ActualWidth / width));
        dc.PushTransform(FrozenDrawing.Value(new TranslateTransform((ActualWidth - width * scale) / 2, (ActualHeight - height * scale) / 2)));
        dc.PushTransform(FrozenDrawing.Value(new ScaleTransform(scale, scale)));
        void Bar(double x, double y, double w, double h, double opacity, double radius = 1.2)
        {
            dc.PushOpacity(opacity);
            dc.DrawRoundedRectangle(ink, null, new Rect(x, y, w, h), radius, radius);
            dc.Pop();
        }
        if (Layout != "Turntable") Bar(0, 0, width, height, .1, 5);
        if (Layout == "Turntable")
        {
            dc.PushClip(Geometry.Parse("M0,0 H27 L19.5,25 H0 Z"));
            dc.DrawEllipse(null,FrozenDrawing.Value(new Pen(ink,3.2)),new Point(13.5,12.5),10,10);
            dc.DrawEllipse(ink,null,new Point(13.5,12.5),6,6);
            dc.Pop();
            dc.PushOpacity(.13);
            dc.DrawGeometry(ink,null,Geometry.Parse("M31,0 H65.5 A12.5,12.5 0 0 1 65.5,25 H24 Q21,25 22,22 L28,2 Q29,0 31,0 Z"));
            dc.Pop();
            dc.DrawLine(FrozenDrawing.Value(new Pen(ink,.9)),new Point(30,3),new Point(24.5,22));
            dc.DrawEllipse(ink,null,new Point(28.6,8),1.15,1.15);
            Bar(35,5,25,1.5,.54);
            Bar(33,11,35,2.5,.95);
            Bar(31,18.5,23,1.5,.54);
        }
        else if (record)
        {
            dc.DrawEllipse(null, FrozenDrawing.Value(new Pen(ink, 5)), new Point(13, 12.5), 7, 7);
            dc.DrawLine(FrozenDrawing.Value(new Pen(ink, 1.6)), new Point(26, 4), new Point(21, 17));
            Bar(31, 5, 26, 3, .94);
            Bar(31, 11, 39, 2, .5);
            Bar(31, 18, 36, 1, .7);
        }
        else if (portrait)
        {
            dc.DrawEllipse(ink, null, new Point(16, 14), 9.5, 9.5);
            dc.DrawEllipse(TryFindResource("AfSettingsSelectionBrush") as Brush ?? Brushes.Gray, null, new Point(16, 14), 2, 2);
            Bar(6, 28, 20, 2.5, .9);
            Bar(9, 33, 14, 2, .45);
        }
        else if (square)
        {
            Bar(3, 3, 33, 28, .32, 3);
            Bar(6, 34, 15, 2.4, .95);
            Bar(28, 34, 5, 2.4, .65);
        }
        else
        {
            double size = height - 6;
            Bar(3, 3, size, size, .32, 3);
            double start = size + 9;
            Bar(start, height / 2 - 1, width - start - 8, 2.5, .95);
            if (!strip)
            {
                Bar(start, height / 2 - 7, width - start - 15, 2, .38);
                Bar(start, height / 2 + 5, width - start - 18, 2, .38);
            }
        }
        dc.Pop();
        dc.Pop();
    }
}
