using System.Windows;
using System.Windows.Media;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Settings;

namespace AFMediaBar.Components;

public partial class TaskBarMediaControl
{
    private FontFamily? _capsuleTypographySource;
    private bool _capsuleLatinScaleEnabled;
    private FontWeight _capsuleTypographyWeight;

    private void ApplyCapsuleTypography()
    {
        var source = TryFindResource("AppPlayerTextFontFamily") as FontFamily ?? SystemFonts.MessageFontFamily;
        var resolvedWeight = TryFindResource("AppPlayerTextFontWeight") is FontWeight resourceWeight
            ? resourceWeight
            : FontWeight.FromOpenTypeWeight(AppearanceSettings.ResolvePlayerTextFontWeight(SettingsManager.Current.Appearance.FontWeight));
        // Anonymous FontFamilyMap containers drop BaseUri and silently break pack:// bundled fonts.
        // The player stack uses Inter at its native metrics. Pure system stacks retain the Latin optical adjustment.
        bool enlargeLatin = _currentMode == WindowMode.Taskbar && !_isVertical
            && source.BaseUri is null && !string.IsNullOrEmpty(source.Source);
        if (ReferenceEquals(source, _capsuleTypographySource)
            && enlargeLatin == _capsuleLatinScaleEnabled
            && resolvedWeight == _capsuleTypographyWeight)
            return;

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
        _measuredLyricFontSize = double.NaN;
        _lastSizeFingerprint = string.Empty;
    }
}
