using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Resources;

namespace AFMediaBar.Views.Windows;

internal partial class TrayPreviewContent : UserControl
{
    private readonly Brush _playingInk, _pausedInk, _labelInk;

    internal TrayPreviewContent()
    {
        InitializeComponent();
        (_playingInk, _pausedInk, _labelInk) = (Playing.Stroke, Paused.Stroke, CenterLabel.Fill);
        Disc.RimIntensity = .21;
        if (!SystemParameters.HighContrast)
        {
            Status.Opacity = .86;
            Artist.Opacity = .89;
            VolumeRow.Opacity = .88;
        }
        Unloaded += (_, _) => StopFeedback();
        if (!SystemParameters.HighContrast && MotionPolicy.ResolveCurrent().UseDecorativeEffects)
            Plate.Effect = new DropShadowEffect { BlurRadius = 10, ShadowDepth = 2, Direction = 270, Opacity = .26 };
    }

    private static bool Animate => !SystemParameters.HighContrast && SystemParameters.ClientAreaAnimation &&
        MotionPolicy.ResolveCurrent().UseDecorativeEffects;

    private static DoubleAnimation Fade(double from, double to, int milliseconds)
    {
        var fade = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(milliseconds))
        {
            FillBehavior = FillBehavior.HoldEnd,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        DisplayRefreshRatePolicy.ApplyDesiredFrameRate(fade);
        return fade;
    }

    // WPF uses the base value until the first animation tick. Keep it transparent
    // even if the compositor paints between Show and the start of this timeline.
    private static void FadeIn(UIElement target, int milliseconds)
    {
        target.Opacity = 0;
        target.BeginAnimation(OpacityProperty, Fade(0, 1, milliseconds));
    }

    internal void Reveal()
    {
        if (!Animate) { Opacity = 1; return; }
        FadeIn(this, 85);
        FadeIn(Caption, 105);
    }

    internal void Retire(Window owner)
    {
        StopFeedback();
        if (!owner.IsVisible || !Animate || Opacity <= .01)
        {
            owner.Close();
            return;
        }

        // A short hover can end during the entrance. Never flash to full opacity.
        var captionOpacity = Caption.Opacity;
        Caption.BeginAnimation(OpacityProperty, null);
        Caption.Opacity = captionOpacity;
        var fade = Fade(Opacity, 0, 80);
        fade.Completed += (_, _) =>
        {
            if (owner.IsVisible) owner.Close();
        };
        BeginAnimation(OpacityProperty, fade);
    }

    private DispatcherTimer? _restore;
    private PreviewFeedback _feedback;

    internal void ShowFeedback(PreviewFeedback feedback)
    {
        long left = feedback.Until - Environment.TickCount64;
        if (left <= 0)
        {
            StopFeedback();
            UpdateHint(null);
            return;
        }
        if (_feedback == feedback) return;
        _feedback = feedback;
        UpdateHint(feedback.Text, feedback.Volume);
        if (_restore == null)
        {
            _restore = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher);
            _restore.Tick += RestoreArtist;
        }
        _restore.Stop();
        _restore.Interval = TimeSpan.FromMilliseconds(left);
        _restore.Start();
    }

    private void RestoreArtist(object? sender, EventArgs args)
    {
        StopFeedback();
        UpdateHint(null);
    }

    private void StopFeedback()
    {
        if (_restore == null) return;
        _restore.Stop();
        _restore.Tick -= RestoreArtist;
        _restore = null;
        _feedback = default;
    }

    // Fractional scaling rounds the margin-constrained plate and a fixed square
    // differently. Cut the sleeve from the arranged face, including its corner radii.
    private void FitSleeve(object sender, SizeChangedEventArgs e)
    {
        var (width, height) = (e.NewSize.Width, e.NewSize.Height);
        double r = Plate.CornerRadius.TopLeft;
        var cut = new StreamGeometry();
        using (var path = cut.Open())
        {
            path.BeginFigure(new Point(r, 0), true, true);
            path.LineTo(new Point(width, 0), false, false);
            path.LineTo(new Point(width - height / 6, height), false, false);
            path.LineTo(new Point(r, height), false, false);
            path.ArcTo(new Point(0, height - r), new Size(r, r), 0, false, SweepDirection.Clockwise, false, false);
            path.LineTo(new Point(0, r), false, false);
            path.ArcTo(new Point(r, 0), new Size(r, r), 0, false, SweepDirection.Clockwise, false, false);
        }
        cut.Freeze();
        Sleeve.Clip = cut;
    }

    private string? _title, _artist, _hint;
    private PreviewVolume? _volume;
    private LocalizationLanguage _language;
    private bool _hasHint, _painted, _contrast, _pullHint;

    private void Label(TextBlock block, string? text)
    {
        var clean = text?.Replace('\r', ' ').Replace('\n', ' ').Replace('\0', ' ').Trim() ?? "";
        if (block.Text == clean && clean.Length > 0) return;
        block.Text = clean;
        block.Visibility = clean.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (block != Level && block.Parent is Grid slot) FitCaption(block, slot);
    }

    private void CaptionWidthChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged && sender is Grid { Children: [TextBlock block] } slot) FitCaption(block, slot);
    }

    // The preview itself is click-through. Reveal a long caption once while the
    // original icon stays hovered, without a mouse hook or polling timer.
    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        Dispatcher.InvokeAsync(() =>
        {
            if (!IsLoaded) return;
            if (Track.Parent is Grid title) FitCaption(Track, title);
            if (ArtistSlot.IsVisible) FitCaption(Artist, ArtistSlot);
        });
    }

    private void FitCaption(TextBlock block, Grid slot)
    {
        double width = slot.ActualWidth;
        slot.OpacityMask = null;
        block.RenderTransform = Transform.Identity;
        block.MaxWidth = double.PositiveInfinity;
        block.HorizontalAlignment = HorizontalAlignment.Stretch;
        block.Width = double.NaN;
        block.TextWrapping = TextWrapping.NoWrap;
        block.TextTrimming = TextTrimming.CharacterEllipsis;
        if (width < 2 || block.Text.Length == 0) return;

        var typeface = new Typeface(block.FontFamily, block.FontStyle, block.FontWeight, block.FontStretch);
        var line = new FormattedText(block.Text, Translations.ActiveCulture, block.FlowDirection, typeface,
            block.FontSize, Brushes.Black, VisualTreeHelper.GetDpi(block).PixelsPerDip);
        double natural = Math.Ceiling(line.Width + Math.Max(0, line.OverhangTrailing));
        if (natural <= width) return;

        if (block == Track)
        {
            // Leave the edition on a second line when possible, rather than
            // wrapping the last character or word into a line by itself.
            line.LineHeight = block.LineHeight;
            double balanced = Math.Ceiling(natural * .55);
            if (balanced < width - 1)
            {
                line.MaxTextWidth = balanced;
                if (line.Height <= 2 * block.LineHeight + .5)
                {
                    block.HorizontalAlignment = AFMediaBar.Components.KineticLyricPresenter.UseRtlShaping(block.Text) ? HorizontalAlignment.Right : HorizontalAlignment.Left;
                    block.MaxWidth = balanced + 1;
                    block.TextWrapping = TextWrapping.Wrap;
                    return;
                }
            }
            line.MaxTextWidth = width - 1;
            if (line.Height <= 2 * block.LineHeight + .5)
            {
                block.TextWrapping = TextWrapping.Wrap;
                return;
            }
        }
        if (!Animate) return;
        block.TextTrimming = TextTrimming.None;
        bool rtl = AFMediaBar.Components.KineticLyricPresenter.UseRtlShaping(block.Text);
        block.HorizontalAlignment = rtl ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        block.Width = natural + 2;
        var shift = new TranslateTransform();
        block.RenderTransform = shift;
        double overhang = block.Width - width;
        var duration = TimeSpan.FromSeconds(Math.Max(.5, overhang / MarqueeTiming.ScrollSpeedDipPerSecond));
        var lead = MarqueeTiming.LeadInDuration;
        var scroll = new DoubleAnimation(0, rtl ? overhang : -overhang, duration) { BeginTime = lead };
        DisplayRefreshRatePolicy.ApplyDesiredFrameRate(scroll);
        shift.BeginAnimation(TranslateTransform.XProperty, scroll);

        // Fade only the edge that still has text beyond it. The first and last
        // characters are fully opaque at rest, even when the caption barely overflows.
        var clear = Color.FromArgb(0, 0, 0, 0);
        var left = new GradientStop(Colors.Black, 0);
        var right = new GradientStop(clear, 1);
        slot.OpacityMask = new LinearGradientBrush(new GradientStopCollection
            { left, new(Colors.Black, .075), new(Colors.Black, .925), right }, 0)
            { MappingMode = BrushMappingMode.Absolute, StartPoint = new(rtl ? width : 0, 0), EndPoint = new(rtl ? 0 : width, 0) };
        var fade = TimeSpan.FromMilliseconds(160);
        var fadeLeft = new ColorAnimation(clear, fade) { BeginTime = lead };
        var fadeRight = new ColorAnimation(Colors.Black, fade) { BeginTime = lead + duration - fade };
        DisplayRefreshRatePolicy.ApplyDesiredFrameRate(fadeLeft);
        DisplayRefreshRatePolicy.ApplyDesiredFrameRate(fadeRight);
        left.BeginAnimation(GradientStop.ColorProperty, fadeLeft);
        right.BeginAnimation(GradientStop.ColorProperty, fadeRight);
    }

    internal void UpdateHint(string? hint, PreviewVolume? volume = null, bool pullHint = false)
    {
        if (_hasHint && _pullHint == pullHint && _hint == hint && volume == _volume && _language == Translations.ActiveLanguage) return;
        _language = Translations.ActiveLanguage;
        _hasHint = true;
        _pullHint = pullHint;
        _hint = hint;
        _volume = volume;

        Label(Hint, volume.HasValue ? null : hint);
        Lift.Visibility = pullHint ? Hint.Visibility : Visibility.Collapsed;
        VolumeRow.Visibility = volume.HasValue ? Visibility.Visible : Visibility.Collapsed;
        Footer.Visibility = volume.HasValue ? Visibility.Visible : Hint.Visibility;
        bool showArtist = Footer.Visibility != Visibility.Visible;
        var slot = showArtist ? ArtistSlot : Footer;
        bool changed = (ArtistSlot.Visibility == Visibility.Visible) != showArtist;
        ArtistSlot.Visibility = showArtist ? Visibility.Visible : Visibility.Hidden;
        if (changed)
        {
            if (showArtist) FitCaption(Artist, ArtistSlot);
            else Artist.RenderTransform = Transform.Identity;
            if (IsLoaded && Animate) FadeIn(slot, 90);
        }
        if (volume is not { } audio) return;

        Gesture.Text = Translations.Get(audio.Modifier switch
        {
            InteractionModifier.LeftMouseButton => "Wheel.Preview.Left",
            InteractionModifier.RightMouseButton => "Wheel.Preview.Right",
            InteractionModifier.Shift => "Wheel.Preview.Shift",
            _ => "Wheel.Preview.Volume"
        });
        // The normal readout already shows a speaker and a value. Keep the
        // shortcut for chord gestures and when there is no level to display.
        Gesture.Visibility = audio.Modifier.HasValue || !audio.Percent.HasValue
            ? Visibility.Visible : Visibility.Collapsed;
        int value = Math.Clamp(audio.Percent ?? 0, 0, 100);
        bool silent = audio.Muted || audio.Percent.HasValue && value == 0;
        Loud.Visibility = !silent && (value >= 50 || !audio.Percent.HasValue)
            ? Visibility.Visible : Visibility.Collapsed;
        Sound.Visibility = silent ? Visibility.Collapsed : Visibility.Visible;
        Silent.Visibility = silent ? Visibility.Visible : Visibility.Collapsed;
        Meter.Visibility = audio.Percent.HasValue ? Visibility.Visible : Visibility.Collapsed;
        // Lay out the fill at its real width so the ends stay circular at low volume.
        var percent = silent ? 0 : value;
        Filled.Width = new GridLength(percent, GridUnitType.Star);
        Remaining.Width = new GridLength(100 - percent, GridUnitType.Star);
        Label(Level, audio.Muted ? Translations.Get("Panel.Feedback.Muted")
            : audio.Percent.HasValue ? $"{value}%" : null);
    }

    internal void Update(MediaSnapshot song, string? hint, PreviewVolume? volume = null, bool pullHint = false)
    {
        UpdateSong(song);
        UpdateHint(hint, volume, pullHint);
    }

    internal void UpdateSong(MediaSnapshot song)
    {
        if (_title != song.Title) Label(Track, _title = song.Title);
        if (_artist != song.Artist) Label(Artist, _artist = song.Artist);
        Playing.Visibility = song.IsPlaying ? Visibility.Visible : Visibility.Collapsed;
        Paused.Visibility = song.IsPlaying ? Visibility.Collapsed : Visibility.Visible;
        Disc.IsPlaying = song.IsPlaying;
        var contrast = SystemParameters.HighContrast;
        if (_painted && ReferenceEquals(Cover.ImageSource, song.Artwork) && _contrast == contrast) return;
        _painted = true;
        _contrast = contrast;
        Cover.ImageSource = song.Artwork;
        bool hasArt = song.Artwork != null;
        Fallback.Visibility = hasArt ? Visibility.Collapsed : Visibility.Visible;
        Sleeve.Visibility = Record.Visibility = hasArt ? Visibility.Visible : Visibility.Collapsed;
        Platter.Margin = new Thickness(0, 0, hasArt ? 0 : 2, 0);
        Status.HorizontalAlignment = hasArt ? HorizontalAlignment.Right : HorizontalAlignment.Center;
        Status.Margin = new Thickness(0, 0, hasArt ? 8 : 0, 0);
        if (!hasArt) BareRecord.ApplyAppearance(contrast);
        if (contrast)
        {
            Playing.Stroke = Paused.Stroke = SystemColors.WindowTextBrush;
            CenterLabel.Fill = SystemColors.WindowBrush;
            Status.Background = SystemColors.WindowBrush;
            Status.Opacity = 1;
        }
        else
        {
            (Playing.Stroke, Paused.Stroke, CenterLabel.Fill) = (_playingInk, _pausedInk, _labelInk);
            Status.Background = null;
            Status.Opacity = .86;
        }

        if (contrast)
        {
            Plate.Background = SystemColors.WindowBrush;
            Rim.BorderBrush = SystemColors.WindowTextBrush;
            Track.Foreground = Artist.Foreground = Gesture.Foreground = Hint.Foreground =
                VolumeInk.Background = Level.Foreground = SystemColors.WindowTextBrush;
            Rail.Background = SystemColors.GrayTextBrush;
            return;
        }
        // Use the same paper / album field as the open card. Avoid dimming a pale
        // sleeve into a generic dark tooltip. Only recompute when the artwork changes.
        var palette = PanelArtworkPalettePolicy.Resolve(song.Artwork);
        var field = PanelColorFieldPolicy.ResolveCardStage(song.Artwork, palette.Accent, palette.Highlight,
            SettingsManager.Current.FullPanelPresentation.VisualTheme, highContrast: false);
        var accent = field.PrintInk ?? palette.Accent;
        Disc.RimColor = accent;
        var light = field.IsLightSurface;
        var ink = light ? Color.FromRgb(22, 22, 26) : Color.FromRgb(252, 252, 252);
        var paper = light ? Color.FromRgb(249, 248, 246) : Color.FromRgb(18, 18, 21);
        // Carry the cover's second pigment across the exposed vinyl, then taper
        // into the same low-contrast field used behind the full player's lyrics.
        var pigment = field.AccentHighlight ?? accent;
        var start = Mix(field.FieldStart, pigment, hasArt ? .32 : 0);
        var middle = Mix(field.FieldMid, paper, .12);
        var end = Mix(field.FieldEnd, paper, .22);
        var wash = new RadialGradientBrush(new GradientStopCollection
        {
            new(start, 0), new(middle, .59), new(end, 1)
        }) { Center = new(.23, .04), GradientOrigin = new(.23, .04), RadiusX = .81, RadiusY = 1.36 };
        wash.Freeze();
        Plate.Background = wash;
        Rim.BorderBrush = Solid(Color.FromArgb(light ? (byte)26 : (byte)21, ink.R, ink.G, ink.B));

        // The nearest caption pixel starts at 37% across the plate.
        var near = Mix(start, middle, .29);
        Color Print(Color color)
        {
            for (int i = 0; i < 8 && (PanelArtworkPalettePolicy.ContrastRatio(color, near) < 4.8 ||
                PanelArtworkPalettePolicy.ContrastRatio(color, middle) < 4.8 ||
                PanelArtworkPalettePolicy.ContrastRatio(color, end) < 4.8); i++)
                color = Mix(color, ink, .25);
            return color;
        }
        var secondary = Solid(Print(Mix(middle, ink, .61)));
        Track.Foreground = Solid(light ? Print(Mix(ink, accent, .55)) : ink);
        Artist.Foreground = Solid(Print(Mix(middle, ink, .76)));
        Gesture.Foreground = Hint.Foreground = secondary;
        Level.Foreground = Solid(Print(Mix(ink, accent, light ? .58 : .23)));
        Rail.Background = Solid(Mix(middle, ink, .15));
        var fill = new LinearGradientBrush(Print(Mix(ink, accent, light ? .55 : .45)),
            Print(Mix(ink, accent, light ? .42 : .08)), 0);
        fill.Freeze();
        VolumeInk.Background = fill;
    }

    private static Color Mix(Color a, Color b, double amount) => Color.FromRgb(
        (byte)(a.R + (b.R - a.R) * amount), (byte)(a.G + (b.G - a.G) * amount),
        (byte)(a.B + (b.B - a.B) * amount));

    private static Brush Solid(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
