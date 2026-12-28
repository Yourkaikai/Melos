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
    internal TrayPreviewContent()
    {
        InitializeComponent();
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
        // PositionFlyout has already picked the anchor. Keep unused transparent
        // space on the desktop side when the taskbar runs down a screen edge.
        Surface.HorizontalAlignment = RenderTransformOrigin switch
        {
            { X: 0, Y: .5 } => HorizontalAlignment.Left,
            { X: 1, Y: .5 } => HorizontalAlignment.Right,
            _ => HorizontalAlignment.Center
        };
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
        if (block != Level && block != Track && block.Parent is Grid slot) FitCaption(block, slot);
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
            FitSurface(measureSong: true);
            if (Credit.IsVisible) FitCaption(Artist, ArtistSlot);
        });
    }

    private static FormattedText MeasureCaption(TextBlock block, double? fontSize = null) =>
        new(block.Text, Translations.ActiveCulture, block.FlowDirection,
            new Typeface(block.FontFamily, block.FontStyle, block.FontWeight, block.FontStretch),
            fontSize ?? block.FontSize, Brushes.Black, VisualTreeHelper.GetDpi(block).PixelsPerDip);

    private static double NaturalWidth(FormattedText line) =>
        Math.Ceiling(line.Width + Math.Max(0, line.OverhangTrailing));

    // Use the same two-line measure for the surface and the title itself.
    // This keeps a short second line from leaving an empty column to its right.
    private double? BalancedTitleWidth(FormattedText line, double natural, double available)
    {
        double width = Math.Ceiling(natural * .55);
        if (width + 1 >= available) return null;
        line.MaxTextWidth = width;
        return line.Height <= 2 * Track.LineHeight + .5 ? NaturalWidth(line) + 1 : null;
    }

    private double _songTextWidth;

    private double FitTitle(double available)
    {
        // Measure with the user's actual player font. A short title gets the
        // cover's display size, and a longer one keeps room for two lines.
        const double compactSize = 15, displaySize = 27;
        var title = MeasureCaption(Track, compactSize);
        double span = NaturalWidth(title);
        // Aim for a single line within the inner four fifths, leaving some
        // of the cover visible between the motif and the right-aligned type.
        double target = available * .8;
        double size = Math.Clamp(Math.Floor(compactSize * target / Math.Max(1, span)), compactSize, displaySize);
        if (size > compactSize)
        {
            var displayWidth = NaturalWidth(MeasureCaption(Track, size));
            if (displayWidth + 2 <= available) span = displayWidth;
            else size = compactSize;
        }
        Track.FontSize = size;
        Track.LineHeight = size == compactSize ? 18 : size + 4;
        if (span <= available) return span;

        title.LineHeight = Track.LineHeight;
        return BalancedTitleWidth(title, span, available) ?? span;
    }

    private void FitSurface(bool measureSong = false)
    {
        double padding = Plate.Margin.Left + Plate.Margin.Right + Caption.Margin.Left + Caption.Margin.Right;
        if (measureSong)
        {
            // The playback mark leads the artist line. Without an artist it
            // moves beside the title so there is no empty second line.
            bool credit = Artist.Text.Length > 0;
            double available = Width - padding;
            double inset = ArtistSlot.Margin.Left;
            Grid.SetRow(Credit, credit ? 1 : 0);
            Credit.Margin = credit ? Byline.Margin : default;
            Credit.Width = credit
                ? Math.Min(available, NaturalWidth(MeasureCaption(Artist)) + inset + 2)
                : Status.Width;
            TitleSlot.Margin = new Thickness(0, 0, credit ? 0 : inset, 0);
            double span = FitTitle(available - TitleSlot.Margin.Right);
            _songTextWidth = Math.Max(span + TitleSlot.Margin.Right, Credit.Width - 2);
            FitCaption(Track, TitleSlot);
        }

        // Normal wheel feedback fits the byline at every size. Only a longer
        // instruction (e.g. a modifier chord) may need additional reading room.
        double text = _songTextWidth;
        if (Footer.Visibility == Visibility.Visible && Hint.Visibility == Visibility.Visible)
            text = Math.Max(text, NaturalWidth(MeasureCaption(Hint)) + (_pullHint ? Lift.Width + Lift.Margin.Right : 0));
        if (VolumeRow.Visibility == Visibility.Visible && Gesture.Visibility == Visibility.Visible)
        {
            VolumeRow.Measure(new Size(double.PositiveInfinity, Byline.Height));
            text = Math.Max(text, VolumeRow.DesiredSize.Width);
        }
        Byline.Visibility = Footer.Visibility == Visibility.Visible || Artist.Text.Length > 0
            ? Visibility.Visible : Visibility.Collapsed;
        Surface.Width = Math.Clamp(Math.Ceiling(text) + 2 + padding, Surface.MinWidth, Width);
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

        var line = MeasureCaption(block);
        double natural = NaturalWidth(line);
        if (natural <= width) return;

        if (block == Track)
        {
            line.LineHeight = block.LineHeight;
            if (BalancedTitleWidth(line, natural, width) is double balanced)
            {
                block.HorizontalAlignment = HorizontalAlignment.Right;
                block.MaxWidth = balanced;
                block.TextWrapping = TextWrapping.Wrap;
                return;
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
        var slot = showArtist ? Credit : Footer;
        bool changed = (Credit.Visibility == Visibility.Visible) != showArtist;
        Credit.Visibility = showArtist ? Visibility.Visible : Visibility.Hidden;
        if (changed)
        {
            if (showArtist) FitCaption(Artist, ArtistSlot);
            else Artist.RenderTransform = Transform.Identity;
            if (IsLoaded && Animate) FadeIn(slot, 90);
        }
        if (volume is not { } audio)
        {
            FitSurface();
            return;
        }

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
        FitSurface();
    }

    internal void Update(MediaSnapshot song, string? hint, PreviewVolume? volume = null, bool pullHint = false)
    {
        UpdateSong(song);
        UpdateHint(hint, volume, pullHint);
    }

    internal void UpdateSong(MediaSnapshot song)
    {
        bool textChanged = _title != song.Title || _artist != song.Artist;
        if (_title != song.Title) Label(Track, _title = song.Title);
        if (_artist != song.Artist) Label(Artist, _artist = song.Artist);
        Playing.Visibility = song.IsPlaying ? Visibility.Visible : Visibility.Collapsed;
        Paused.Visibility = song.IsPlaying ? Visibility.Collapsed : Visibility.Visible;
        var contrast = SystemParameters.HighContrast;
        if (_painted && ReferenceEquals(Cover.ImageSource, song.Artwork) && _contrast == contrast)
        {
            if (textChanged) FitSurface(measureSong: true);
            return;
        }
        bool showCover = !contrast && song.Artwork != null;
        bool layoutChanged = !_painted || showCover != (Sleeve.Visibility == Visibility.Visible);
        _painted = true;
        _contrast = contrast;
        Cover.ImageSource = song.Artwork;
        Sleeve.Visibility = showCover ? Visibility.Visible : Visibility.Collapsed;
        Caption.Margin = new Thickness(showCover ? 70 : 16, 0, 14, 0);
        if (layoutChanged || textChanged) FitSurface(measureSong: true);
        if (contrast)
        {
            Plate.Background = SystemColors.WindowBrush;
            Track.Foreground = Artist.Foreground = Gesture.Foreground = Hint.Foreground =
                Playing.Stroke = Paused.Stroke = VolumeInk.Background = Level.Foreground = SystemColors.WindowTextBrush;
            Rail.Background = SystemColors.GrayTextBrush;
            return;
        }

        var pigment = ArtworkColorSampler.TrySample(song.Artwork, out var sample)
            ? sample.RawPrimary : Color.FromRgb(32, 32, 35);
        // The artwork extends behind all text. Bound the contrast even if the
        // brightest or darkest part of a photo lands under the smaller byline.
        bool light = PanelArtworkPalettePolicy.ContrastRatio(pigment, Colors.Black) >= 6;
        var ink = light ? Color.FromRgb(18, 17, 20) : Colors.White;
        var paper = light ? Colors.White : Colors.Black;
        var worst = light ? Colors.Black : Colors.White;
        double opacity = .1;
        var tone = pigment;
        for (int i = 0; i < 20 && PanelArtworkPalettePolicy.ContrastRatio(ink, Mix(tone, worst, opacity)) < 4.8; i++)
            tone = Mix(tone, paper, .04);
        // Dark or pale artwork has more room to show detail below the lettering.
        while (opacity < .35 && PanelArtworkPalettePolicy.ContrastRatio(ink, Mix(tone, worst, opacity + .05)) > 5)
            opacity += .05;
        Plate.Background = Solid(tone);
        Cover.Opacity = opacity;
        var backdrop = Mix(tone, worst, opacity);
        Brush MutedInk(double minimum)
        {
            for (int weight = 76; weight < 100; weight += 2)
            {
                var candidate = Mix(tone, ink, weight / 100d);
                if (PanelArtworkPalettePolicy.ContrastRatio(candidate, backdrop) >= minimum)
                    return Solid(candidate);
            }
            return Solid(ink);
        }
        Track.Foreground = Level.Foreground = VolumeInk.Background = Solid(ink);
        Artist.Foreground = Hint.Foreground = Gesture.Foreground = MutedInk(4.6);
        Playing.Stroke = Paused.Stroke = MutedInk(3.1);
        Rail.Background = Solid(Color.FromArgb(64, ink.R, ink.G, ink.B));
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
