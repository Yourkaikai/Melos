using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Components;

namespace AFMediaBar.Views.Windows;

public partial class TaskbarFullPanelWindow
{
    private const int MaximumOutgoingTrackLayers = 4;
    private MediaSnapshot? _presentedTrack;
    private Grid? _outgoingArtwork;
    private Canvas? _outgoingCaptions;
    private TrackPresentationChange _pendingTrackChange;
    private long _trackPresentationVersion;
    private bool _trackTransitionEventsAttached;
    private bool _trackTransitionsDisposed;
    private bool _fadeIncomingArtwork;

    private TimeSpan TrackTransitionDuration => TimeSpan.FromMilliseconds(385 * (0.65 + 0.35 * Math.Clamp(PanelMotionStrength, 0, 1)));

    private void BeginTrackPresentationTransition(MediaSnapshot next)
    {
        if (_trackTransitionsDisposed) return;
        if (!_trackTransitionEventsAttached)
        {
            IsVisibleChanged += TrackPresentation_VisibilityChanged;
            MediaInfoSection.IsVisibleChanged += TrackPresentation_VisibilityChanged;
            Unloaded += TrackPresentation_Unloaded;
            _trackTransitionEventsAttached = true;
        }
        var change = TrackPresentationPolicy.Compare(_presentedTrack, next);
        bool animate = TrackPresentationPolicy.ShouldAnimate(_presentedTrack is not null,
            IsVisible && MediaInfoSection.IsVisible, next.IsConnected, _isClosing, ResolvePanelMotion(), PanelMotionStrength);
        _presentedTrack = next;
        _pendingTrackChange = default;
        // Clear the outgoing recording before an untitled guide. A new title may arrive before the fade finishes.
        if (!animate || (_onboardingBannerMode == PanelOnboardingBannerMode.None && !ConnectionPanelStatePolicy.HasTitledTrack(next)))
        {
            if (change.HasChanges || _outgoingArtwork?.Children.Count > 0 || _outgoingCaptions?.Children.Count > 0 || _paletteDestinations.Count > 0)
                SettleTrackPresentationTransitions();
            return;
        }
        if (!change.HasChanges) return;

        _trackPresentationVersion++;
        _pendingTrackChange = change;
        if (change.ArtworkChanged)
        {
            EnsureOutgoingArtwork();
            if (ArtworkBorder.IsVisible && ArtworkImage.Source is { } source)
            {
                FrameworkElement previous = PanoramicPortrait.IsVisible
                    ? new ContentPresenter { Content = source, ContentTemplate = PanoramicPortrait.ContentTemplate }
                    : new Image { Source = source, Stretch = Stretch.UniformToFill };
                previous.Opacity = ArtworkImage.Opacity;
                previous.IsHitTestVisible = false;
                RenderOptions.SetBitmapScalingMode(previous, BitmapScalingMode.HighQuality);
                _outgoingArtwork!.Children.Insert(0, previous);
                TrimTrackLayers(_outgoingArtwork);
            }
            _fadeIncomingArtwork = ArtworkImage.Source is null && next.Artwork is not null;
            GlassControlMotion.Animate(ArtworkImage, OpacityProperty, _fadeIncomingArtwork ? 0 : 1, TimeSpan.Zero, false);
        }
        if (change.CaptionChanged && MediaTextPanel.IsVisible && TryCaptureCaption() is { } oldCaption)
        {
            EnsureOutgoingCaptions();
            _outgoingCaptions!.Children.Add(oldCaption);
            TrimTrackLayers(_outgoingCaptions);
            foreach (var element in CaptionTransitionElements())
                GlassControlMotion.Animate(element, OpacityProperty, 0, TimeSpan.Zero, false);
        }
    }

    private void CompleteTrackPresentationTransition()
    {
        if (_trackTransitionsDisposed || !_pendingTrackChange.HasChanges) return;
        if (!IsVisible || !MediaInfoSection.IsVisible || !ResolvePanelMotion().UseDecorativeEffects || PanelMotionStrength <= 0)
        {
            SettleTrackPresentationTransitions();
            return;
        }
        long version = _trackPresentationVersion;
        if (_pendingTrackChange.ArtworkChanged && _fadeIncomingArtwork)
        {
            _fadeIncomingArtwork = false;
            GlassControlMotion.Animate(ArtworkImage, OpacityProperty, 1, TrackTransitionDuration, true, completed: () =>
            {
                if (_trackTransitionsDisposed || version != _trackPresentationVersion) return;
                if (_snapshot.Artwork is not null && ArtworkBorder.Visibility == Visibility.Visible)
                    ArtworkPlaceholder.Visibility = Visibility.Collapsed;
            });
        }
        FadeOutgoingTrackLayers(_outgoingArtwork, version, TrackTransitionDuration);
        var captionDuration = TimeSpan.FromMilliseconds(Math.Min(300, TrackTransitionDuration.TotalMilliseconds));
        if (_pendingTrackChange.CaptionChanged)
        {
            foreach (var element in CaptionTransitionElements())
                GlassControlMotion.Animate(element, OpacityProperty, 1, captionDuration, true);
        }
        FadeOutgoingTrackLayers(_outgoingCaptions, version, captionDuration);
        _pendingTrackChange = default;
    }

    private UIElement[] CaptionTransitionElements() => [TitleText, ArtistText];

    private void EnsureOutgoingArtwork()
    {
        if (_outgoingArtwork is not null || ArtworkImageClipHost.Parent is not Grid hostGrid) return;
        _outgoingArtwork = new Grid
        {
            IsHitTestVisible = false,
            ClipToBounds = true
        };
        int idx = hostGrid.Children.IndexOf(ArtworkImageClipHost);
        hostGrid.Children.Insert(idx + 1, _outgoingArtwork);
    }

    private void EnsureOutgoingCaptions()
    {
        if (_outgoingCaptions is not null) return;
        _outgoingCaptions = new Canvas { IsHitTestVisible = false };
        Panel.SetZIndex(_outgoingCaptions, 5);
        MediaInfoSection.Children.Add(_outgoingCaptions);
    }

    private Image? TryCaptureCaption()
    {
        double width = MediaTextPanel.ActualWidth, height = MediaTextPanel.ActualHeight;
        if (width <= 0 || height <= 0 || width > 2000 || height > 1000) return null;
        try
        {
            var dpi = VisualTreeHelper.GetDpi(MediaTextPanel);
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(width * dpi.DpiScaleX),
                (int)Math.Ceiling(height * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            var visual = new DrawingVisual();
            var sourceBrush = new VisualBrush(MediaTextPanel) { Stretch = Stretch.Fill, AutoLayoutContent = false };
            try
            {
                using (var context = visual.RenderOpen())
                    context.DrawRectangle(sourceBrush, null, new Rect(0, 0, width, height));
                bitmap.Render(visual);
            }
            finally
            {
                sourceBrush.Visual = null;
                using var clear = visual.RenderOpen();
            }
            bitmap.Freeze();
            var old = new Image { Source = bitmap, Width = width, Height = height, IsHitTestVisible = false };
            var position = MediaTextPanel.TransformToAncestor(MediaInfoSection).Transform(new Point());
            Canvas.SetLeft(old, position.X);
            Canvas.SetTop(old, position.Y);
            return old;
        }
        catch (InvalidOperationException) { return null; }
    }

    private void FadeOutgoingTrackLayers(Panel? layers, long version, TimeSpan duration)
    {
        if (layers is null) return;
        foreach (UIElement layer in layers.Children.Cast<UIElement>().ToArray())
        {
            double current = layer.Opacity;
            layer.BeginAnimation(OpacityProperty, null);
            layer.Opacity = current;
            var animation = DisplayRefreshRatePolicy.AtCurrentRate(new DoubleAnimation(current, 0, duration)
            {
                FillBehavior = FillBehavior.Stop,
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });
            animation.Completed += (_, _) =>
            {
                if (_trackTransitionsDisposed || version != _trackPresentationVersion) return;
                layer.Opacity = 0;
                layer.BeginAnimation(OpacityProperty, null);
                layers.Children.Remove(layer);
            };
            layer.BeginAnimation(OpacityProperty, animation, HandoffBehavior.SnapshotAndReplace);
        }
    }

    private static void TrimTrackLayers(Panel layers)
    {
        while (layers.Children.Count > MaximumOutgoingTrackLayers)
        {
            var faintest = layers.Children.Cast<UIElement>().MinBy(layer => layer.Opacity)!;
            faintest.BeginAnimation(OpacityProperty, null);
            layers.Children.Remove(faintest);
        }
    }

    private void TrackPresentation_VisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!IsVisible || !MediaInfoSection.IsVisible) SettleTrackPresentationTransitions();
    }

    private void TrackPresentation_Unloaded(object sender, RoutedEventArgs e) => SettleTrackPresentationTransitions();

    private void RefreshTrackTransitionPolicy()
    {
        if (!ResolvePanelMotion().UseDecorativeEffects || PanelMotionStrength <= 0)
            SettleTrackPresentationTransitions();
    }

    private void SettleTrackPresentationTransitions()
    {
        _trackPresentationVersion++;
        _pendingTrackChange = default;
        _fadeIncomingArtwork = false;
        foreach (var element in CaptionTransitionElements())
            GlassControlMotion.Animate(element, OpacityProperty, 1, TimeSpan.Zero, false);
        GlassControlMotion.Animate(ArtworkImage, OpacityProperty, 1, TimeSpan.Zero, false);
        if (ArtworkPlaceholder is not null)
            ArtworkPlaceholder.Visibility = _snapshot.Artwork is null || ArtworkBorder.Visibility == Visibility.Collapsed
                ? Visibility.Visible : Visibility.Collapsed;
        foreach (var layers in new Panel?[] { _outgoingArtwork, _outgoingCaptions })
        {
            if (layers is null) continue;
            foreach (UIElement layer in layers.Children) layer.BeginAnimation(OpacityProperty, null);
            layers.Children.Clear();
        }
        StopArtworkPaletteTransitions();
    }

    private void StopTrackPresentationTransitions()
    {
        _trackTransitionsDisposed = true;
        SettleTrackPresentationTransitions();
        _presentedTrack = null;
        if (_outgoingArtwork?.Parent is Grid grid) grid.Children.Remove(_outgoingArtwork);
        if (_outgoingCaptions is not null) MediaInfoSection.Children.Remove(_outgoingCaptions);
        _outgoingArtwork = null;
        _outgoingCaptions = null;
        if (!_trackTransitionEventsAttached) return;
        IsVisibleChanged -= TrackPresentation_VisibilityChanged;
        MediaInfoSection.IsVisibleChanged -= TrackPresentation_VisibilityChanged;
        Unloaded -= TrackPresentation_Unloaded;
        _trackTransitionEventsAttached = false;
    }
}
