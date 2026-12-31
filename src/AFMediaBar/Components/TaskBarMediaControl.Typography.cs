using System.Windows;
using System.Windows.Media;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Settings;

namespace AFMediaBar.Components;

public partial class TaskBarMediaControl
{
    // Keep a final ideograph with its neighbours without inserting breaks into the original title.
    internal static double BalancedSideCaption(string text, double available, double fontSize)
    {
        if (text.Length < 4 || !double.IsFinite(available) || fontSize <= 0) return available;
        int columns = (int)Math.Floor(available / fontSize);
        if (columns < 3 || text.Length <= columns || text.Length % columns != 1) return available;
        foreach (char ch in text)
            if (ch is < '\u3400' or > '\u9fff') return available;

        int lines = (text.Length + columns - 1) / columns;
        int balanced = (text.Length + lines - 1) / lines;
        return Math.Min(available, balanced * fontSize + 1);
    }

    private FontFamily? _capsuleTypographySource;
    private double _requestedTitleSize, _requestedArtistSize;

    // Fit from the layout's original size on every change. Using the fitted
    // size again would leave the line small after a font or monitor change.
    private void FitTaskbarFonts(double textWidth = double.PositiveInfinity)
    {
        if (_currentMode != WindowMode.Taskbar || _requestedTitleSize <= 0) return;
        var family = _capsuleTypographySource ?? SongLyrics.FontFamily;
        if (_isVertical)
        {
            if (!double.IsFinite(textWidth)) return;
            // Keep at least three full CJK glyphs across the vertical reading
            // column. Otherwise a large preference can force cover-only mode.
            double column = Math.Max(10, Math.Floor((textWidth - 2) / 3));
            SongTitle.FontSize = Math.Min(_requestedTitleSize, column);
            double lyricLimit = column;
            if (SongLyricsSecondaryContainer.Visibility == Visibility.Visible && double.IsFinite(SongLyrics.MaxHeight))
                lyricLimit = Math.Min(lyricLimit, FitMediaLine(column, SongLyrics.MaxHeight / 3, family.LineSpacing, false));
            SongLyrics.FontSize = Math.Min(_requestedTitleSize, lyricLimit);
            SongArtist.FontSize = Math.Min(_requestedArtistSize, column);
            return;
        }

        // The record can shrink below the reading height. Measure hidden
        // lines at their normal size so restoring the title needs no new song.
        var height = Math.Max(0, NormalTaskbarHeight - MainBorder.BorderThickness.Top - MainBorder.BorderThickness.Bottom);
        SongTitle.FontSize = FitMediaLine(_requestedTitleSize, height, family.LineSpacing, HasLyricRail);
        if (_trackNotice) SongArtist.FontSize = Math.Min(_requestedArtistSize, Math.Round(SongTitle.FontSize * .85));
        SongLyrics.FontSize = HasTwoTaskbarRows
            ? FitMediaLine(_requestedTitleSize, TaskbarLyricRowHeight(height) + 1, family.LineSpacing, false)
            : SongTitle.FontSize;
    }

    internal static double FitMediaLine(double requested, double height, double lineSpacing, bool rail)
    {
        double usable = Math.Max(1, height - (rail ? 6 : 2));
        return Math.Min(requested, Math.Max(1, Math.Floor(usable / Math.Max(1, lineSpacing))));
    }

    private bool _capsuleLatinScaleEnabled;
    private FontWeight _capsuleTypographyWeight;

    private bool ApplyCapsuleTypography()
    {
        var source = ActiveSystemStyle is not null
            ? SystemTaskbarFont
            : TryFindResource("AppPlayerTextFontFamily") as FontFamily ?? SystemFonts.MessageFontFamily;
        var resolvedWeight = TryFindResource("AppPlayerTextFontWeight") is FontWeight resourceWeight
            ? resourceWeight
            : FontWeight.FromOpenTypeWeight(AppearanceSettings.ResolvePlayerTextFontWeight(SettingsManager.Current.Appearance.FontWeight));
        // Keep the compact reading line light at the default weight. Honour explicit heavy faces.
        if (_currentMode == WindowMode.Taskbar && SettingsManager.Current.Appearance.FontWeight < 600)
            resolvedWeight = FontWeights.Medium;

        // Anonymous FontFamilyMap containers drop BaseUri and silently break pack:// bundled fonts.
        // The player stack uses Inter at its native metrics. Pure system stacks retain the Latin optical adjustment.
        bool enlargeLatin = _currentMode == WindowMode.Taskbar && !_isVertical
            && source.BaseUri is null && !string.IsNullOrEmpty(source.Source);
        var style = _currentMode == WindowMode.Taskbar && !_isVertical && SettingsManager.Current.TaskbarExperience.CapsuleLyricsItalic
            ? FontStyles.Italic : FontStyles.Normal;
        if (ReferenceEquals(source, _capsuleTypographySource)
            && SongLyrics.FontStyle == style
            && enlargeLatin == _capsuleLatinScaleEnabled
            && resolvedWeight == _capsuleTypographyWeight)
            return false;

        SongLyrics.FontStyle = SongLyricsSecondary.FontStyle = style;
        _measuredMediaTextKey = default;
        _capsuleTypographySource = source;
        _capsuleLatinScaleEnabled = enlargeLatin;
        _capsuleTypographyWeight = resolvedWeight;
        FontFamily family = source;
        if (enlargeLatin)
        {
            // Scale Latin glyphs inside the font, keeping CJK size, the line box and the shared baseline intact.
            family = new FontFamily { Baseline = source.Baseline, LineSpacing = source.LineSpacing };
            family.FamilyMaps.Add(new FontFamilyMap
            {
                Unicode = "0000-024F,1E00-1EFF",
                Target = source.Source,
                Scale = 1.06
            });
            family.FamilyMaps.Add(new FontFamilyMap { Target = source.Source });
        }

        Resources["CapsuleMediaTextFontFamily"] = family;
        Resources["CapsuleMediaTextFontWeight"] = resolvedWeight;
        // Vertical fitting needs a real column width from the geometry pass.
        if (!_isVertical) FitTaskbarFonts();
        _measuredLyricFontSize = double.NaN;
        _lastSizeFingerprint = string.Empty;
        return true;
    }
}
