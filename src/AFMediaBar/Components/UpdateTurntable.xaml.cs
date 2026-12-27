using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Utils;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace AFMediaBar.Components;

/// <summary>
/// 更新卡片里的唱机。唱针受固定臂长约束，唱标按独立的角速度转动。
/// A fixed-length pickup follows download progress independently of platter rotation.
/// </summary>
public partial class UpdateTurntable : UserControl
{
    private Brush _sleeve = PrintInk(90, 94, 100);
    private Brush _reverseInk = PrintInk(181, 185, 192);
    private static readonly Brush Charcoal = PrintInk(26, 28, 32);
    private static readonly Geometry PrintedGrooves = DrawGrooves();
    private bool _onRecord;
    private bool _stopped;
    private double _speed;

    public UpdateTurntable()
    {
        InitializeComponent();
        BlueNoiseDitherBrush.Apply(Paper, System.Windows.Shapes.Shape.FillProperty, true);
        Grooves.Data = PrintedGrooves;
        SetSleeve(false, false, false);
        PositionRecord(0);
    }

    private static readonly DependencyProperty ExposureProperty = DependencyProperty.Register(
        "Exposure", typeof(double), typeof(UpdateTurntable),
        new PropertyMetadata(0d, (d, e) => ((UpdateTurntable)d).PositionRecord((double)e.NewValue)));

    internal void SetPrintColors(Brush sleeve, Brush label, Brush reverseInk)
    {
        _sleeve = sleeve;
        _reverseInk = reverseInk;
        RecordLabel.Fill = label;
        Cover.Background = SideLetter.Text == "B" ? Charcoal : sleeve;
        Grooves.Stroke = SideLetter.Text == "B" ? reverseInk : Charcoal;
    }

    internal void SetSleeve(bool open, bool back, bool animate, bool waitForArm = false)
    {
        if (!open)
        {
            SideLetter.Text = back ? "B" : "A";
            Cover.Background = back ? Charcoal : _sleeve;
            Grooves.Stroke = back ? _reverseInk : Charcoal;
        }

        GlassControlMotion.Animate(this, ExposureProperty, open ? 1 : 0,
            TimeSpan.FromMilliseconds(open ? 540 : 610), animate,
            delay: TimeSpan.FromMilliseconds(waitForArm ? 530 : 0),
            easing: new CubicEase { EasingMode = EasingMode.EaseInOut });
    }

    private void PositionRecord(double exposure)
    {
        // First clear the jacket's lip, then settle the same record onto the spindle.
        double pull = Math.Clamp(exposure / .8, 0, 1);
        double mount = Math.Clamp((exposure - .25) / .75, 0, 1);
        JacketShift.X = -182 * pull;
        Jacket.Visibility = pull == 1 ? Visibility.Hidden : Visibility.Visible;
        PlatterShift.X = 55 * (1 - mount);
        PlatterScale.ScaleX = PlatterScale.ScaleY = .68 + .32 * mount;
        Pickup.Opacity = Math.Clamp((mount - .58) / .42, 0, 1);
    }

    private static SolidColorBrush PrintInk(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    private static StreamGeometry DrawGrooves()
    {
        var grooves = new StreamGeometry();
        using (var pen = grooves.Open())
        {
            for (int i = 0; i < 24; i++)
            {
                double y = 69 + i * 4.5;
                pen.BeginFigure(new Point(-2, y), false, false);
                pen.BezierTo(new Point(45, y - 41), new Point(67, y + 67),
                    new Point(154, y + 6 - i * .55), true, true);
            }
        }
        grooves.Freeze();
        return grooves;
    }


    // Pivot (175,36), spindle (66,114). Groove spacing stays even as the needle moves inward.
    internal static double TrackingAngle(double fraction)
    {
        const double arm = 134;
        double distance = Math.Sqrt(109 * 109 + 78 * 78);
        double radius = 97 - 54 * Math.Clamp(fraction, 0, 1);
        double offset = Math.Acos((distance * distance + arm * arm - radius * radius) / (2 * distance * arm));
        return (Math.Atan2(109, 78) - offset) * 180 / Math.PI;
    }

    internal void SetProgress(double fraction, bool waiting, bool stopped, bool reducedMotion)
    {
        bool onRecord = !waiting && !stopped && (double)GetValue(ExposureProperty) >= .96;
        if (reducedMotion || (_stopped && !stopped))
        {
            LabelRotation.BeginAnimation(RotateTransform.AngleProperty, null);
            LabelRotation.Angle = 0;
            _speed = 0;
        }

        // Update the base angle continuously. A relative offset lets the pickup lower
        // onto a moving groove even when the first block arrives during the approach.
        double angle = onRecord ? TrackingAngle(fraction) : 0;
        double previousAngle = ArmRotation.Angle;
        ArmRotation.Angle = angle;
        if (reducedMotion || !IsVisible)
        {
            ArmRotation.BeginAnimation(RotateTransform.AngleProperty, null);
        }
        else if (_onRecord != onRecord)
        {
            var travel = DisplayRefreshRatePolicy.AtCurrentRate(new DoubleAnimation(previousAngle - angle, 0,
                TimeSpan.FromSeconds(onRecord ? .42 : .64))
            {
                IsAdditive = true,
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut },
                FillBehavior = FillBehavior.Stop
            });
            ArmRotation.BeginAnimation(RotateTransform.AngleProperty, travel);
        }
        _onRecord = onRecord;

        if (stopped && !_stopped && !reducedMotion && IsVisible && _speed > 0)
        {
            // Preserve velocity at the handoff to a constant-deceleration coast.
            double from = LabelRotation.Angle;
            const double duration = .56;
            LabelRotation.Angle = from + _speed * duration / 2;
            LabelRotation.BeginAnimation(RotateTransform.AngleProperty, DisplayRefreshRatePolicy.AtCurrentRate(new DoubleAnimation
            {
                From = from, To = LabelRotation.Angle, Duration = TimeSpan.FromSeconds(duration),
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            }));
            _speed = 0;
        }
        _stopped = stopped;
    }

    internal void Advance(double seconds, bool verifying)
    {
        if (_stopped)
            return;

        _speed += ((verifying ? 34 : 68) - _speed) * (1 - Math.Exp(-seconds * 5));
        LabelRotation.Angle = (LabelRotation.Angle + seconds * _speed) % 360;
    }
}
