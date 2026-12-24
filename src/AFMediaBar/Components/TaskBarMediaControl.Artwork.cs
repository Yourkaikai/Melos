using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Services;

namespace AFMediaBar.Components;

public partial class TaskBarMediaControl
{
    private static readonly TimeSpan ArtworkReflectionDuration = TimeSpan.FromMilliseconds(280);
    private long _artworkSwapGeneration;
    private DispatcherTimer? _spotifyCoverWait;

    // Windows publishes the new title before the thumbnail has decoded. Keep the outgoing
    // frame only in this control, never in the shared playback or library identity.
    private MediaSnapshot PrepareSpotifyFrame(MediaSnapshot incoming)
    {
        if (_currentMode != WindowMode.Taskbar || !incoming.IsConnected || !_snapshot.IsConnected ||
            !SpotifyTransport.IsDesktopSource(incoming.SourceId) || incoming.SourceId != _snapshot.SourceId ||
            incoming.Artwork is not null || _snapshot.Artwork is null)
        {
            StopSpotifyCoverWait();
            return incoming;
        }

        // Repeated timeline notifications must not extend the wait indefinitely.
        if (_spotifyCoverWait is null)
        {
            _spotifyCoverWait = new DispatcherTimer(DispatcherPriority.Render, Dispatcher)
                { Interval = TimeSpan.FromMilliseconds(150) };
            _spotifyCoverWait.Tick += OnSpotifyCoverTimeout;
            _spotifyCoverWait.Start();
        }
        return incoming with { Artwork = _snapshot.Artwork };
    }

    private void StopSpotifyCoverWait()
    {
        if (_spotifyCoverWait is not { } timer) return;
        timer.Stop();
        timer.Tick -= OnSpotifyCoverTimeout;
        _spotifyCoverWait = null;
    }

    private void OnSpotifyCoverTimeout(object? sender, EventArgs args)
    {
        if (sender is null || !ReferenceEquals(sender, _spotifyCoverWait)) return;
        StopSpotifyCoverWait();
        // Use the latest clock and recording even if several skips arrived while decoding.
        ApplySongInfo(_snapshot with { Artwork = null }, spotifyTransition: true);
    }

    internal void ApplyArtworkSourceWithSwap(ImageSource artwork, MotionProfile motion)
    {
        if (ReferenceEquals(SongImage.ImageSource, artwork))
            return;

        // On a rapid retarget, keep the cover that still dominates the disc as the outgoing layer.
        var outgoing = SongImageOutgoing.Opacity > 0.5 ? SongImageOutgoingBrush.ImageSource : SongImage.ImageSource;
        bool reflectionInFlight = SongImageReflection.Opacity > 0;
        StopArtworkSwap();
        SongImage.ImageSource = artwork;
        BackgroundImage.Source = artwork;

        if (outgoing is null || ReferenceEquals(outgoing, artwork) || !CanAnimateArtworkSwap(motion))
            return;

        var generation = _artworkSwapGeneration;
        SongImageOutgoingBrush.Stretch = SongImage.Stretch;
        SongImageOutgoingBrush.ImageSource = outgoing;
        SongImageOutgoing.Opacity = 1;
        var dissolve = new DoubleAnimation(1, 0, motion.StandardDuration) { EasingFunction = CreateEaseOut() };
        dissolve.Completed += (_, _) =>
        {
            if (generation == _artworkSwapGeneration)
                ClearOutgoingArtwork();
        };
        SongImageOutgoing.BeginAnimation(OpacityProperty, dissolve);

        if (_currentMode == WindowMode.Taskbar && motion.UseDecorativeEffects && !reflectionInFlight)
        {
            SongImageReflection.Opacity = 1;
            var sweep = new DoubleAnimation(SongImageReflectionShift.X, -SongImageReflectionShift.X, ArtworkReflectionDuration);
            sweep.Completed += (_, _) =>
            {
                if (generation == _artworkSwapGeneration)
                    ClearArtworkReflection();
            };
            SongImageReflectionShift.BeginAnimation(TranslateTransform.XProperty, sweep);
        }
    }

    private void UpdateDiscReflection(double entrance)
    {
        double radius = Math.Min(SongImageBorder.ActualWidth, SongImageBorder.ActualHeight) / 2;
        if (radius <= 0 || CapsuleRimGlow.VocalFlow == 0 || !SongImageBorder.IsVisible || SongImage.ImageSource is null)
        {
            RestDiscReflection(false);
            return;
        }

        var centre = SongImageBorder.TranslatePoint(new Point(SongImageBorder.ActualWidth / 2,
            SongImageBorder.ActualHeight / 2), CapsuleRimGlow);
        double gain = CapsuleRimGlow.ArtworkReflectionGain(centre, radius, out var direction) * entrance;
        if (DiscLightTilt.HasAnimatedProperties)
        {
            DiscLightTilt.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            DiscLightTilt.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        }
        if (DiscLightFace.HasAnimatedProperties) DiscLightFace.BeginAnimation(OpacityProperty, null);
        if (gain <= 0.001)
        {
            RestDiscReflection(false);
            return;
        }

        // Foreshorten the lit axis as the near lip lifts. The transparent circular hit surface stays fixed.
        double bearing = Math.Atan2(direction.Y, direction.X) * 180 / Math.PI;
        if (Math.Abs(DiscLightRotate.Angle - bearing) >= 0.08)
        {
            DiscLightUnrotate.Angle = -bearing;
            DiscLightRotate.Angle = DiscLightAngle.Angle = bearing;
        }
        double centerX = 1.18 * radius;
        if (Math.Abs(DiscLightTilt.CenterX - centerX) >= 0.05)
            DiscLightTilt.CenterX = centerX;
        double scaleX = 1 - 0.052 * gain;
        double scaleY = 1 + 0.012 * gain;
        if (Math.Abs(DiscLightTilt.ScaleX - scaleX) >= 0.0005)
            DiscLightTilt.ScaleX = scaleX;
        if (Math.Abs(DiscLightTilt.ScaleY - scaleY) >= 0.0005)
            DiscLightTilt.ScaleY = scaleY;
        double targetFaceOpacity = gain * (_isDarkAppearance ? 0.82 : 0.69);
        if (Math.Abs(DiscLightFace.Opacity - targetFaceOpacity) >= 0.002)
            DiscLightFace.Opacity = targetFaceOpacity;
    }

    private void RestDiscReflection(bool animate)
    {
        if (DiscLightFace is null || DiscLightTilt is null) return;
        if (animate && DiscLightTilt.HasAnimatedProperties) return;
        if (DiscLightTilt.ScaleX == 1 && DiscLightFace.Opacity == 0 && !DiscLightTilt.HasAnimatedProperties) return;
        var duration = TimeSpan.FromMilliseconds(180);
        GlassControlMotion.Animate(DiscLightTilt, ScaleTransform.ScaleXProperty, 1, duration, animate);
        GlassControlMotion.Animate(DiscLightTilt, ScaleTransform.ScaleYProperty, 1, duration, animate);
        GlassControlMotion.Animate(DiscLightFace, OpacityProperty, 0, duration, animate);
    }

    private bool CanAnimateArtworkSwap(MotionProfile motion) =>
        motion.UseTransitions && IsLoaded && SongImageBorder.IsVisible && !IsAdvancePruned;

    private void StopArtworkSwap()
    {
        _artworkSwapGeneration++;
        ClearOutgoingArtwork();
        ClearArtworkReflection();
    }

    private void ClearOutgoingArtwork()
    {
        if (SongImageOutgoingBrush.ImageSource is null)
            return;

        SongImageOutgoing.BeginAnimation(OpacityProperty, null);
        SongImageOutgoing.Opacity = 0;
        SongImageOutgoingBrush.ImageSource = null;
    }

    private void ClearArtworkReflection()
    {
        if (SongImageReflection.Opacity == 0)
            return;

        SongImageReflectionShift.BeginAnimation(TranslateTransform.XProperty, null);
        SongImageReflection.Opacity = 0;
    }
}
