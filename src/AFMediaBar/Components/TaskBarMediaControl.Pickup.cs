using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Layout;

namespace AFMediaBar.Components;

public partial class TaskBarMediaControl
{
    private Border? _pickupEdge;
    private bool _winding;

    internal double AlbumAngle => (SongImageSpin.Angle + SongImagePressTurn.Angle)%360;

    private static DoubleAnimation PickupTween(double start, double end, int ms, EasingMode mode)
    {
        var animation = new DoubleAnimation(start,end,TimeSpan.FromMilliseconds(ms))
            { EasingFunction = new QuadraticEase { EasingMode = mode } };
        DisplayRefreshRatePolicy.ApplyDesiredFrameRate(animation);
        return animation;
    }

    // The tightest part of the press is brief. Let the shell breathe back
    // a little as the album reaches its carrying speed, without moving the grip.
    internal void PressToLift(ScaleTransform scale, double anchor, bool carried = false)
    {
        if (!CurrentMotion.UseDecorativeEffects || SystemParameters.HighContrast) return;
        double length = Math.Max(80,ActualWidth);
        double tight = 1 - Math.Min(.074,21/length);
        double held = 1 - Math.Min(.046,13/length);
        var squeeze = new DoubleAnimationUsingKeyFrames();
        squeeze.KeyFrames.Add(new LinearDoubleKeyFrame(scale.ScaleX,TimeSpan.Zero));
        if (!carried)
        {
            squeeze.KeyFrames.Add(new SplineDoubleKeyFrame(.979,TimeSpan.FromMilliseconds(84),new KeySpline(.2,.7,.3,1)));
            squeeze.KeyFrames.Add(new SplineDoubleKeyFrame(tight,TimeSpan.FromMilliseconds(265),new KeySpline(.4,0,.3,1)));
        }
        squeeze.KeyFrames.Add(new SplineDoubleKeyFrame(held,TimeSpan.FromMilliseconds(carried?130:392),new KeySpline(.24,.1,.22,1)));
        DisplayRefreshRatePolicy.ApplyDesiredFrameRate(squeeze);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty,squeeze);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty,squeeze);

        if (Content is Grid root && MainBorder.ActualHeight > 1)
        {
            if (_pickupEdge != null) root.Children.Remove(_pickupEdge);
            var tint = CapsuleRimGlow.AccentColor;
            var ink = SongTitle.Foreground is SolidColorBrush fg ? fg.Color : Colors.White;
            if (tint.A < 48) tint = ink;
            Color Tint(byte alpha) => Color.FromArgb(alpha,(byte)((2*tint.R+ink.R)/3),
                (byte)((2*tint.G+ink.G)/3),(byte)((2*tint.B+ink.B)/3));
            var brush = new RadialGradientBrush
            {
                Center = new Point(anchor,.5), GradientOrigin = new Point(anchor,.5),
                RadiusY = 1.34, RadiusX = 1.35,
                GradientStops = { new(Tint(65),0),new(Tint(88),.47),new(Tint(235),.77),new(Tint(0),1) }
            };
            var edge = _pickupEdge = new Border
            {
                Width = MainBorder.ActualWidth, Height = MainBorder.ActualHeight,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                BorderThickness = new Thickness(1.14), CornerRadius = MainBorder.CornerRadius,
                BorderBrush = brush, IsHitTestVisible = false, Opacity = carried ? .67 : 0
            };
            root.Children.Add(edge);
            if (!carried)
            {
                brush.BeginAnimation(RadialGradientBrush.RadiusXProperty,PickupTween(.034,1.35,376,EasingMode.EaseInOut));
                edge.BeginAnimation(OpacityProperty,PickupTween(0,1,156,EasingMode.EaseIn));
            }
        }
        if (UseRoundedCover) return;
        if (carried) StartCarrySpin(AlbumAngle);
        else
        {
            _winding = true;
            double from = SongImagePressTurn.Angle;
            var wind = PickupTween(from,from+CapsuleCardGesture.PressDegrees(ArtworkSpinDegreesPerSecond),
                CapsuleCardGesture.PressMs,EasingMode.EaseIn);
            wind.Completed += (_,_) =>
            {
                if (_winding && IsVisible) StartCarrySpin(AlbumAngle);
            };
            SongImagePressTurn.BeginAnimation(RotateTransform.AngleProperty,wind);
        }
    }

    private void ResetCoverTurn()
    {
        _winding = false;
        if (SongImagePressTurn.HasAnimatedProperties)
            SongImagePressTurn.BeginAnimation(RotateTransform.AngleProperty, null);
        SongImagePressTurn.Angle = 0;
        SongImageSpin.Angle = 0;
    }

    internal void StartCarrySpin(double angle)
    {
        if (UseRoundedCover)
        {
            ResetCoverTurn();
            return;
        }
        _winding = false;
        double from = angle - SongImageSpin.Angle;
        double delta = CapsuleCardGesture.HeldSpeed - ArtworkSpinDegreesPerSecond;
        var spin = new DoubleAnimation(from,from+delta,TimeSpan.FromSeconds(1))
        {
            IsCumulative = true, RepeatBehavior = RepeatBehavior.Forever
        };
        DisplayRefreshRatePolicy.ApplyDesiredFrameRate(spin);
        SongImagePressTurn.BeginAnimation(RotateTransform.AngleProperty,spin);
    }

    internal void EndLift(bool coast)
    {
        _winding = false;
        var wind = SongImagePressTurn;
        if (UseRoundedCover) ResetCoverTurn();
        else if (wind.HasAnimatedProperties)
        {
            double angle = AlbumAngle;
            wind.BeginAnimation(RotateTransform.AngleProperty,null);
            SongImageSpin.Angle = angle;
            if (coast && IsVisible && CurrentMotion.UseDecorativeEffects)
            {
                const int ms = 245;
                double delta = (CapsuleCardGesture.HeldSpeed-ArtworkSpinDegreesPerSecond)*ms/2000;
                var slow = PickupTween(0,delta,ms,EasingMode.EaseOut);
                slow.Completed += (_,_) =>
                {
                    if (!_winding) EndLift(false);
                };
                wind.BeginAnimation(RotateTransform.AngleProperty,slow);
            }
        }
        if (_pickupEdge is not { } edge || Content is not Grid root) return;
        _pickupEdge = null;
        if (!IsVisible) { root.Children.Remove(edge); return; }
        var fade = PickupTween(edge.Opacity,0,170,EasingMode.EaseOut);
        fade.Completed += (_,_) => root.Children.Remove(edge);
        edge.BeginAnimation(OpacityProperty,fade);
    }
}
