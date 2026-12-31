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

    internal double TrailingInset { get; init; } = TaskbarTrailingMargin;

    internal static double ResolveTaskbarDiscSize(double barHeight, int scale = 100)
    {
        const double ratio = TaskbarHorizontalLayout.ArtworkDiameterDip / TaskbarHorizontalLayout.HeightDip;
        double normal = Math.Clamp(Math.Round(barHeight * ratio / 2) * 2, Math.Clamp(barHeight - 2, 16, 20), 32);
        if (scale == 100) return normal;
        return Math.Clamp(Math.Round(normal * scale / 100d), 16, Math.Max(16, barHeight - 2));
    }

    // Without artwork the title needs the same end-cap clearance on both sides.
    internal static double HorizontalLeadingInset(double barHeight, bool artworkVisible, int scale = 100) => artworkVisible
        ? Math.Max(0, Math.Round((barHeight - ResolveTaskbarDiscSize(barHeight, scale)) / 2) + TaskbarLeadingExtraInset)
        : TaskbarTrailingMargin;

    // Canvas coordinates start inside the border, while the width includes both edges.
    // Mirror the actual top offset for a square cover, including when the rim is hidden.
    private static double ArtworkInset(double height, int scale, bool square, double border, bool trailing)
    {
        if (!square) return HorizontalLeadingInset(height, true, scale) + (trailing ? 2 : 0);
        double top = Math.Max(0, (height - ResolveTaskbarDiscSize(height, scale)) / 2 - border);
        return trailing ? top + 2 * border : top;
    }

    internal static (double Leading, double Trailing) Insets(IReadOnlyList<TaskbarRestComponent> parts, double height,
        int scale, bool square = false, double border = 1)
    {
        bool left = parts.Count > 0 && parts[0] == TaskbarRestComponent.Artwork;
        bool right = parts.Count > 1 && parts[^1] == TaskbarRestComponent.Artwork;
        return (left ? ArtworkInset(height, scale, square, border, false) : TaskbarTrailingMargin,
            right ? ArtworkInset(height, scale, square, border, true) : TaskbarTrailingMargin);
    }

    // Measure the *target* footprint even before switching surface. Otherwise the
    // 125% corner can reject a slot that the thinner normal surface just accepted.
    internal static double CornerMinimum(double minimum, double artworkFootprint, double availableHeightDip,
        int scale = 100, bool atEdge = true, bool square = false, double border = 1, bool trailing = false)
    {
        if (artworkFootprint <= 0) return minimum;
        var height = Math.Clamp(availableHeightDip, TaskbarHorizontalLayout.HeightDip * .70,
            TaskbarHorizontalLayout.HeightDip * 1.25);
        double inset = atEdge ? ArtworkInset(height, scale, square, border, trailing) : 0;
        return minimum - artworkFootprint + inset + ResolveTaskbarDiscSize(height, scale);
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
            TrailingInset, sectionGap, WidthOf, double.PositiveInfinity);
        return TaskbarRestLayoutPolicy.Fit(visible, connected, availableWidth, required, sectionGap, WidthOf, PlayOnlyWidth);
    }
}
