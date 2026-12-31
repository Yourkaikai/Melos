using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using AFMediaBar.Classes.Services;

namespace AFMediaBar.Components;

/// <summary>HiFi 播放器的播放控制与收藏图标。 / Playback and favorite glyphs for the HiFi player.</summary>
public enum HiFiTransportGlyph { Playback, Previous, Next, Repeat, Heart, Sequential, Shuffle, Radar, ShuffleAll, ShuffleOne, Once }

/// <summary>
/// The listening deck's original transport family. All glyphs share a fixed 24-unit
/// viewport, optical alignment and rounded terminals, independent of font metrics.
/// </summary>
public sealed class HiFiTransportIcon : Control
{
    public static readonly DependencyProperty GlyphProperty = DependencyProperty.Register(
        nameof(Glyph), typeof(HiFiTransportGlyph), typeof(HiFiTransportIcon),
        new FrameworkPropertyMetadata(HiFiTransportGlyph.Playback, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsPlayingProperty = DependencyProperty.Register(
        nameof(IsPlaying), typeof(bool), typeof(HiFiTransportIcon),
        new PropertyMetadata(false, OnPlayingChanged));

    public static readonly DependencyProperty IsRepeatOneProperty = DependencyProperty.Register(
        nameof(IsRepeatOne), typeof(bool), typeof(HiFiTransportIcon),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(
        nameof(Fill), typeof(Brush), typeof(HiFiTransportIcon),
        new FrameworkPropertyMetadata(Brushes.Transparent, FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly DependencyProperty PlaybackProgressProperty = DependencyProperty.Register(
        nameof(PlaybackProgress), typeof(double), typeof(HiFiTransportIcon),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly Geometry Play = FrozenGeometry(
        "M7,4.45 C7,3.15 8.25,2.45 9.35,3.13 L20.05,10.46 C21.18,11.2 21.18,12.8 20.05,13.54 L9.35,20.87 C8.25,21.55 7,20.85 7,19.55 Z");
    private static readonly Geometry NextTriangle = FrozenGeometry(
        "M4.25,5.6 C4.25,4.45 5.35,3.85 6.3,4.48 L15.35,10.65 C16.33,11.3 16.33,12.7 15.35,13.35 L6.3,19.52 C5.35,20.15 4.25,19.55 4.25,18.4 Z");
    private static readonly Geometry RepeatArrows = FrozenGeometry(
        "M19.5,6.5 H8 A5,5 0 0 0 3,11.5 M16.5,3.5 L19.5,6.5 16.5,9.5 M4.5,17.5 H16 A5,5 0 0 0 21,12.5 M7.5,14.5 L4.5,17.5 7.5,20.5");
    private static readonly Geometry RepeatOne = FrozenGeometry(
        "M11.1,10.3 L12.6,9.4 V14.5 M11.2,14.5 H14");
    private static readonly Geometry Sequential = FrozenGeometry(
        "M3.5,6 H14 M3.5,12 H12 M3.5,18 H20.5 M17,14.5 L20.5,18 17,21.5");
    private static readonly Geometry Shuffle = FrozenGeometry(
        "M3,6 H5.5 C8,6 9,7.5 10.3,9.4 M13.8,14.6 C15.3,17 16.4,18 18,18 H21 M3,18 H5.5 C10,18 13,6 18,6 H21 M17.8,2.8 L21,6 17.8,9.2 M17.8,14.8 L21,18 17.8,21.2");
    private static readonly Geometry Radar = FrozenGeometry(
        "M20,10 A8.3,8.3 0 1 1 14,4 M16,12 A4,4 0 1 1 12,8 M12,12 L20,4");
    // Leave room for the rounded outline inside the shared 24-unit drawing viewport.
    private static readonly Geometry Heart = FrozenGeometry(
        "M12,19.55 C10.15,18.1 4.55,14.15 4.1,10.25 C3.78,7.45 5.55,5.35 8.0,5.35 C9.65,5.35 11.0,6.15 12,7.5 C13.0,6.15 14.35,5.35 16.0,5.35 C18.45,5.35 20.22,7.45 19.9,10.25 C19.45,14.15 13.85,18.1 12,19.55 Z");
    private static readonly MatrixTransform Mirror = FrozenMirror();

    static HiFiTransportIcon()
    {
        ForegroundProperty.OverrideMetadata(typeof(HiFiTransportIcon),
            new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender));
        FocusableProperty.OverrideMetadata(typeof(HiFiTransportIcon), new FrameworkPropertyMetadata(false));
        IsHitTestVisibleProperty.OverrideMetadata(typeof(HiFiTransportIcon), new FrameworkPropertyMetadata(false));
    }

    public HiFiTransportIcon()
    {
        Loaded += (_, _) => SettlePlaybackState();
        Unloaded += (_, _) => SettlePlaybackState();
    }

    public HiFiTransportGlyph Glyph
    {
        get => (HiFiTransportGlyph)GetValue(GlyphProperty);
        set => SetValue(GlyphProperty, value);
    }

    public bool IsPlaying
    {
        get => (bool)GetValue(IsPlayingProperty);
        set => SetValue(IsPlayingProperty, value);
    }

    public bool IsRepeatOne
    {
        get => (bool)GetValue(IsRepeatOneProperty);
        set => SetValue(IsRepeatOneProperty, value);
    }

    public Brush Fill
    {
        get => (Brush)GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    private double PlaybackProgress => (double)GetValue(PlaybackProgressProperty);
    private Pen? _stroke;
    private MatrixTransform? _scaleTransform;
    private long _playbackAnimationVersion;
    private bool _useWindowsGlyph;
    internal bool UseWindowsGlyph
    {
        get => _useWindowsGlyph;
        set
        {
            if (_useWindowsGlyph == value) return;
            _useWindowsGlyph = value;
            SettlePlaybackState();
            InvalidateVisual();
        }
    }

    private static void OnPlayingChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        var icon = (HiFiTransportIcon)sender;
        var from = icon.PlaybackProgress;
        var target = (bool)e.NewValue ? 1.0 : 0.0;
        icon.SettlePlaybackState();
        if (icon.UseWindowsGlyph || !icon.IsLoaded || !MotionPolicy.ResolveCurrent().UseTransitions || GlassControlMotion.GetMotionStrength(icon) <= 0)
            return;

        long version = icon._playbackAnimationVersion;
        icon.SetValue(PlaybackProgressProperty, from);
        var animation = new DoubleAnimation(from, target, TimeSpan.FromMilliseconds(160))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };
        animation.Completed += (_, _) =>
        {
            if (version != icon._playbackAnimationVersion) return;
            icon.SetValue(PlaybackProgressProperty, target);
            icon.BeginAnimation(PlaybackProgressProperty, null);
        };
        DisplayRefreshRatePolicy.ApplyDesiredFrameRate(animation);
        icon.BeginAnimation(PlaybackProgressProperty, animation, HandoffBehavior.SnapshotAndReplace);
    }

    private void SettlePlaybackState()
    {
        _playbackAnimationVersion++;
        BeginAnimation(PlaybackProgressProperty, null);
        SetValue(PlaybackProgressProperty, IsPlaying ? 1.0 : 0.0);
    }

    // Returning 24 unconditionally makes WPF render at 24 inside a smaller fixed slot,
    // then install an inner layout clip (20 for the former heart). Respect the slot so
    // OnRender scales the entire silhouette and pen to the available size.
    protected override Size MeasureOverride(Size constraint) =>
        new(Math.Min(24, constraint.Width), Math.Min(24, constraint.Height));

    protected override void OnRender(DrawingContext drawing)
    {
        base.OnRender(drawing);
        double scale = Math.Min(ActualWidth, ActualHeight) / 24;
        if (scale <= 0 || Foreground is null) return;
        var matrix = new Matrix(scale, 0, 0, scale, (ActualWidth - 24 * scale) / 2, (ActualHeight - 24 * scale) / 2);
        if (_scaleTransform?.Matrix != matrix)
            _scaleTransform = FrozenDrawing.Value(new MatrixTransform(matrix));
        drawing.PushTransform(_scaleTransform);
        if (UseWindowsGlyph && SystemTransportGlyphs.Find(Glyph, IsPlaying) is { } native)
        {
            drawing.DrawGeometry(Foreground, null, native);
            drawing.Pop();
            return;
        }
        Pen? pen = null;
        if (Glyph is not (HiFiTransportGlyph.Playback or HiFiTransportGlyph.Previous or HiFiTransportGlyph.Next))
        {
            if (_stroke?.Brush != Foreground)
            {
                _stroke = new Pen(Foreground, 1.85) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
                if (Foreground.IsFrozen) _stroke.Freeze();
            }
            pen = _stroke;
        }
        switch (Glyph)
        {
            case HiFiTransportGlyph.Playback:
                double progress = Math.Clamp(PlaybackProgress, 0, 1);
                if (progress < 1)
                {
                    drawing.PushOpacity(1 - progress);
                    drawing.DrawGeometry(Foreground, null, Play);
                    drawing.Pop();
                }
                if (progress > 0)
                {
                    drawing.PushOpacity(progress);
                    drawing.DrawRoundedRectangle(Foreground, null, new Rect(4.8, 3.75, 4.8, 16.5), 1.1, 1.1);
                    drawing.DrawRoundedRectangle(Foreground, null, new Rect(14.4, 3.75, 4.8, 16.5), 1.1, 1.1);
                    drawing.Pop();
                }
                break;
            case HiFiTransportGlyph.Previous:
            case HiFiTransportGlyph.Next:
                if (Glyph == HiFiTransportGlyph.Previous) drawing.PushTransform(Mirror);
                drawing.DrawGeometry(Foreground, null, NextTriangle);
                drawing.DrawRoundedRectangle(Foreground, null, new Rect(18.5, 4.2, 2.35, 15.6), 1.175, 1.175);
                if (Glyph == HiFiTransportGlyph.Previous) drawing.Pop();
                break;
            case HiFiTransportGlyph.Repeat:
                drawing.DrawGeometry(null, pen, RepeatArrows);
                if (IsRepeatOne)
                {
                    var numberPen = pen!.Clone();
                    numberPen.Thickness = 1.45;
                    if (numberPen.CanFreeze) numberPen.Freeze();
                    drawing.DrawGeometry(null, numberPen, RepeatOne);
                }
                break;
            case HiFiTransportGlyph.Sequential:
                drawing.DrawGeometry(null, pen, Sequential);
                break;
            case HiFiTransportGlyph.Once:
                drawing.DrawGeometry(null, pen, SinglePlay);
                break;
            case HiFiTransportGlyph.Shuffle:
                drawing.DrawGeometry(null, pen, Shuffle);
                break;
            case HiFiTransportGlyph.ShuffleAll:
            case HiFiTransportGlyph.ShuffleOne:
                drawing.PushTransform(FrozenDrawing.Value(new ScaleTransform(0.78, 0.78, 2, 3)));
                drawing.DrawGeometry(null, pen, Shuffle);
                drawing.Pop();
                if (Glyph == HiFiTransportGlyph.ShuffleOne)
                {
                    drawing.PushTransform(FrozenDrawing.Value(new TranslateTransform(7.5, 6.8)));
                    drawing.DrawGeometry(null, pen, RepeatOne);
                    drawing.Pop();
                }
                else
                    drawing.DrawEllipse(null, pen, new Point(19.4, 19.1), 2.9, 2.1);
                break;
            case HiFiTransportGlyph.Radar:
                drawing.DrawGeometry(null, pen, Radar);
                break;
            case HiFiTransportGlyph.Heart:
                // Filled hearts retain the same silhouette; outlines use the shared rounded pen.
                if (HasVisibleFill(Fill))
                    drawing.DrawGeometry(Fill, null, Heart);
                else
                    drawing.DrawGeometry(null, pen, Heart);
                break;
        }
        drawing.Pop();
    }

    private static readonly Geometry SinglePlay = FrozenGeometry("M4,12 H18 M14.5,8.5 L18,12 14.5,15.5 M20.8,6 V18");

    private static bool HasVisibleFill(Brush? fill) =>
        fill is not null
        && !ReferenceEquals(fill, Brushes.Transparent)
        && fill.Opacity > 0
        && fill is not SolidColorBrush { Color.A: 0 };

    private static Geometry FrozenGeometry(string data)
    {
        var geometry = Geometry.Parse(data);
        geometry.Freeze();
        return geometry;
    }

    private static MatrixTransform FrozenMirror()
    {
        var transform = new MatrixTransform(-1, 0, 0, 1, 24, 0);
        transform.Freeze();
        return transform;
    }
}
