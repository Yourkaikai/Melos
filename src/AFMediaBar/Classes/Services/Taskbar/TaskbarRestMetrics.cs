using AFMediaBar.Classes.Services.Layout;
using AFMediaBar.Classes.Settings;

namespace AFMediaBar.Classes.Services;

/// <summary>横向胶囊与设置预览共用的实际占位尺寸（DIP）。/ Physical layout metrics in DIP shared by the horizontal capsule and its preview.</summary>
internal readonly record struct TaskbarRestMetrics(double ArtworkWidth, double SpectrumWidth, double ButtonSize, double PlayButtonWidth = 24)
{
    // At minimum size the square shell keeps a 16 DIP record and a one DIP rim.
    internal const double MinimumRecordSlotDip = 18;

    internal static double FittedHeight(double width, double normalHeight) =>
        width >= MinimumRecordSlotDip && width < normalHeight ? width : normalHeight;

    internal const double TaskbarMediaControlsWidth = 76;
    internal const double TaskbarCompactTextWidth = 40;
    internal const double TaskbarTrailingMargin = 14;
    internal const double TaskbarWidgetPadding = 0;
    private const double TaskbarPerformanceWidth = 74;
    private const double TaskbarLeadingExtraInset = 2;

    internal static double ResolveTaskbarDiscSize(double barHeight)
    {
        const double ratio = TaskbarHorizontalLayout.ArtworkDiameterDip / TaskbarHorizontalLayout.HeightDip;
        return Math.Clamp(Math.Round(barHeight * ratio / 2) * 2, Math.Clamp(barHeight - 2, 16, 20), 32);
    }

    // Without artwork the title needs the same end-cap clearance on both sides.
    internal static double HorizontalLeadingInset(double barHeight, bool artworkVisible) => artworkVisible
        ? Math.Max(0, Math.Round((barHeight - ResolveTaskbarDiscSize(barHeight)) / 2) + TaskbarLeadingExtraInset)
        : TaskbarTrailingMargin;

    // Measure the *target* footprint even before switching surface. Otherwise the
    // 125% corner can reject a slot that the thinner normal surface just accepted.
    internal static double CornerMinimum(double minimum, double artworkFootprint, double availableHeightDip)
    {
        if (artworkFootprint <= 0) return minimum;
        var height = Math.Clamp(availableHeightDip, TaskbarHorizontalLayout.HeightDip * .70,
            TaskbarHorizontalLayout.HeightDip * 1.25);
        return minimum - artworkFootprint + HorizontalLeadingInset(height, true) + ResolveTaskbarDiscSize(height);
    }

    internal double WidthOf(TaskbarRestComponent component) => component switch
    {
        TaskbarRestComponent.Artwork => Math.Max(0, ArtworkWidth),
        TaskbarRestComponent.Spectrum => SpectrumWidth,
        TaskbarRestComponent.MediaControls => TaskbarMediaControlsWidth + TaskbarWidgetPadding * 2,
        TaskbarRestComponent.Performance => TaskbarPerformanceWidth + TaskbarWidgetPadding * 2,
        TaskbarRestComponent.Favorite or TaskbarRestComponent.OutputDevice or TaskbarRestComponent.Volume => ButtonSize + TaskbarWidgetPadding * 2,
        _ => 0
    };

    internal double PlayOnlyWidth => PlayButtonWidth + 2 * TaskbarWidgetPadding;

    internal (bool PlayOnly, bool IconsOnly) Fit(List<TaskbarRestComponent> visible, bool connected,
        double availableWidth, double leadingInset, double measuredTextWidth, double sectionGap)
    {
        double readingMinimum = measuredTextWidth > 0
            ? Math.Min(TaskbarCompactTextWidth + 4, measuredTextWidth + 10)
            : TaskbarCompactTextWidth + 4;
        double required = TaskbarExperiencePolicy.CalculateRestWidth(visible, leadingInset, readingMinimum,
            TaskbarTrailingMargin, sectionGap, WidthOf, double.PositiveInfinity);
        return TaskbarRestLayoutPolicy.Fit(visible, connected, availableWidth, required, sectionGap, WidthOf, PlayOnlyWidth);
    }
}
