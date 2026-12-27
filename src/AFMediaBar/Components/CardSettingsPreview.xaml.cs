using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using AFMediaBar.Classes.Services.Layout;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Views.Windows;

namespace AFMediaBar.Components;

/// <summary>可定位设置的静态卡片小样，不连接播放命令。 / A navigable card sample without media commands.</summary>
public partial class CardSettingsPreview : UserControl
{
    private CardPreviewLayout _layout;
    private bool _hasArtist;

    public CardSettingsPreview() => InitializeComponent();

    // Limit the drawing, letting the text request extra space when accessibility fonts wrap.
    internal void FitPageHeight(double height) =>
        Stage.Height = height < 330 ? 72 : height < 440 ? 94 : 132;

    internal void ReleaseMedia()
    {
        ArtworkBrush.ImageSource = null;
        Vinyl.Visibility = Visibility.Visible;
        Heading.ClearValue(TextBlock.TextProperty);
        Detail.ClearValue(TextBlock.TextProperty);
        Caption.ClearValue(AutomationProperties.HelpTextProperty);
    }

    internal void Update(CardPreviewLayout layout, PlayerVisualTheme theme, Brush solid, Brush ink,
        ImageSource? artwork, string? title, string? artist, double backgroundOpacity = 1,
        PanelThemeSamples? samples = null)
    {
        bool hasArtist = !string.IsNullOrWhiteSpace(artist);
        bool changed = _layout != layout || _hasArtist != hasArtist;
        _layout = layout;
        _hasArtist = hasArtist;
        bool contrast = SystemParameters.HighContrast;
        bool useSolid = theme == PlayerVisualTheme.SolidColor;
        Texture.Source = contrast ? null : samples?.Texture(theme) ?? PanelThemeSwatch.Texture(theme);
        Surface.Background = contrast ? SystemColors.WindowBrush : useSolid ? solid :
            Texture.Source != null ? Brushes.Black : (Brush)FindResource("Charcoal");
        bool squareArt = layout.Desktop && layout.Square;
        Surface.Opacity = contrast || squareArt ? 1 : backgroundOpacity;
        DesktopBackdrop.Visibility = Surface.Opacity < 1 ? Visibility.Visible : Visibility.Collapsed;
        DesktopWallpaper.Opacity = ink is SolidColorBrush { Color.R: < 128 } ? 0.18 : 1;
        TextElement.SetForeground(Body, contrast ? SystemColors.WindowTextBrush :
            squareArt ? Brushes.White : useSolid ? ink : Brushes.White);
        ArtworkBrush.ImageSource = artwork;
        bool record = layout.TitleKey is "DesktopCard.Style.LandscapeVinyl" or "DesktopCard.Style.Turntable";
        Turntable.Visibility = Show(record && !contrast);
        ContrastTurntable.Visibility = Show(record && contrast);
        Artwork.Visibility = Show(!record);
        Vinyl.Visibility = Show(!record && artwork == null);
        if (artwork == null)
        {
            SampleRecord.ApplyAppearance(contrast);
            RecordEdge.Stroke = VinylPlaceholder.RimBrush(true, contrast, false);
        }
        AutomationProperties.SetHelpText(Caption, title ?? string.Empty);
        // A sample line belongs to the fictional track only. Never attach made-up lyrics to a real song.
        string line = string.IsNullOrWhiteSpace(title) ? "Loc.Settings.Preview.SampleLyric" : "Loc.Settings.Preview.Synced";
        if ((layout.Strip || (layout.Desktop && layout.Square)) && layout.Lyrics)
            Heading.SetResourceReference(TextBlock.TextProperty, line);
        else if (string.IsNullOrWhiteSpace(title))
            Heading.SetResourceReference(TextBlock.TextProperty, "Loc.Settings.Preview.Track");
        else
            Heading.Text = title;
        if (layout.Lyrics)
            Detail.SetResourceReference(TextBlock.TextProperty, line);
        else
            Detail.Text = artist ?? string.Empty;

        if (!changed)
        {
            Caption.Background = Transport.Background = contrast ? SystemColors.WindowBrush :
                squareArt ? Brushes.Black : Brushes.Transparent;
            return;
        }
        Hint.SetResourceReference(TextBlock.TextProperty, "Loc." + layout.HintKey);
        LayoutTitle.SetResourceReference(TextBlock.TextProperty, "Loc." + layout.TitleKey);
        SetTarget(LayoutLink, layout.LayoutTarget);
        SetTarget(Cover, layout.CoverTarget);
        SetTarget(Caption, layout.TextTarget);
        SetTarget(Transport, layout.PlaybackTarget);
        SetTarget(Audio, "Common.AudioControl");
        InvalidateMeasure();
        ArrangeParts();
    }

    private static void SetTarget(Button part, string key)
    {
        if (key == part.Tag as string) return;
        part.Tag = key;
        part.SetResourceReference(AutomationProperties.NameProperty, "Loc." + key);
        part.SetResourceReference(ToolTipProperty, "Loc." + key);
    }

    private void Locate_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string target } && Window.GetWindow(this) is SettingsWindow settings)
            settings.NavigateToSetting(target, _layout.Mode);
    }

    private static Visibility Show(bool show) => show ? Visibility.Visible : Visibility.Collapsed;

    protected override Size MeasureOverride(Size constraint)
    {
        if (_layout.Width > 0)
        {
            // Center the artwork and its label as one group. Preserve the playable area when text must wrap.
            Notes.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            const double horizontalInsets = 28; // Padding, border, and layout rounding.
            double budget = Math.Clamp(constraint.Width - horizontalInsets - Notes.DesiredSize.Width, 154, 368);
            Stage.Width = Math.Floor(_layout.Fit(budget, Stage.Height).Width);
        }
        return base.MeasureOverride(constraint);
    }

    private void OnStageSizeChanged(object sender, SizeChangedEventArgs e) => ArrangeParts();

    private void ArrangeParts()
    {
        if (_layout.Width <= 0 || Stage.ActualWidth <= 0 || Stage.ActualHeight <= 0) return;
        var (w, h) = _layout.Fit(Math.Min(368, Stage.ActualWidth), Stage.ActualHeight);
        Body.Width = w;
        Body.Height = h;
        var clip = new RectangleGeometry(new Rect(0, 0, w, h), 9, 9);
        clip.Freeze();
        Body.Clip = clip;

        bool stacked = _layout.Square || (_layout.Portrait && _layout.Cover);
        bool summary = _layout.Strip || (!_layout.Transport && !(_layout.Lyrics && _layout.Audio));
        double controls = Math.Min(29, Math.Max(21, h * 0.29));
        double audio = _layout.Audio ? Math.Min(32, w * 0.35) : 0;
        double left = _layout.Cover && !stacked ? Math.Min(h, w * 0.43) : 0;
        bool fullBleed = _layout.Desktop && _layout.Square;
        double top = stacked ? _layout.Square ? h - controls - (fullBleed ? 20 : 0)
            : Math.Min(w, h - controls - 20) : 0;
        top = Math.Max(0, top);
        double dockTop = summary ? 0 : h - controls;
        double dockLeft = _layout.Strip ? w * 0.70 : left;
        double captionWidth = _layout.Strip ? dockLeft - left : w - left - (summary ? audio : 0);
        double captionHeight = summary ? h : dockTop - top;
        Place(Cover, _layout.Cover, 0, 0, stacked ? w : left, stacked ? top : h);
        Place(Caption, fullBleed || !_layout.Square, left, top, captionWidth, captionHeight);
        Place(Transport, _layout.Transport, dockLeft, dockTop, w - dockLeft - audio, h - dockTop);
        Place(Audio, _layout.Audio, w - audio, dockTop, audio, h - dockTop);
        Caption.Background = Transport.Background = SystemParameters.HighContrast ? SystemColors.WindowBrush :
            fullBleed ? Brushes.Black : Brushes.Transparent;
        bool tiny = captionWidth < 112;
        TextLines.Visibility = Show(!tiny);
        MiniLines.Visibility = Show(tiny);
        MiniLyric.Visibility = Show(_layout.Lyrics);
        Heading.FontSize = captionHeight > 55 ? 14 : 12;
        Detail.Visibility = Show(!_layout.Strip && captionHeight >= 38 &&
            (_layout.Lyrics || _hasArtist));
    }

    private static void Place(Button part, bool visible, double x, double y, double width, double height)
    {
        part.Visibility = Show(visible);
        if (!visible) return;
        Canvas.SetLeft(part, x);
        Canvas.SetTop(part, y);
        part.Width = Math.Max(0, width);
        part.Height = Math.Max(0, height);
    }
}
