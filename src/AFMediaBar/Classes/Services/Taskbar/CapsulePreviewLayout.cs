using AFMediaBar.Classes.Services.Layout;
using AFMediaBar.Classes.Settings;

namespace AFMediaBar.Classes.Services;

/// <summary>预览与任务栏共用部件顺序和显隐规则，示例状态不写入设置。 / Preview scenarios share the shell's visibility and order without persisting mock playback.</summary>
internal readonly record struct CapsulePreviewLayout(
    IReadOnlyList<TaskbarRestComponent> Parts, bool ShowProgress, bool Vertical, bool Idle, bool PlayOnly = false,
    bool Trimmed = false, double DisplayWidthDip = double.NaN)
{
    internal const double MaximumDisplayWidthDip = 536;

    internal bool IsRecordOnly => Idle && !Vertical && Parts is [TaskbarRestComponent.Artwork];

    // A simulated cover is useful when disconnected. Don't attribute its colors to a real track without artwork.
    internal static CapsuleBackgroundMode ResolveBackground(CapsuleBackgroundMode requested, bool idle,
        bool highContrast, bool hasSong, bool hasArtwork, bool corner = false) =>
        corner || idle || highContrast || (requested == CapsuleBackgroundMode.AlbumColor && hasSong && !hasArtwork)
            ? CapsuleBackgroundMode.Transparent : requested;

    // The demo has a timeline. A live stream without one must not reserve a progress rail.
    internal static double MinimumPlayingWidth(AppSettings settings, bool hasTimeline = true)
    {
        var bar = settings.TaskbarExperience;
        var parts = VisibleParts(settings, idle: false);
        var (metrics, leading, gap, _) = Measure(settings, parts);
        double hover = bar.HoverLayerEnabled
            ? TaskbarExperiencePolicy.CalculateHoverLayerWidth(bar.HoverControls, hasTimeline, bar.Density, bar.ComponentSpacingDip)
            : 0;
        return TaskbarExperiencePolicy.CalculateRestWidth(parts, leading, hover, metrics.TrailingInset,
            gap, metrics.WidthOf, double.PositiveInfinity);
    }

    private static List<TaskbarRestComponent> VisibleParts(AppSettings settings, bool idle)
    {
        var bar = settings.TaskbarExperience;
        var visibility = new TaskbarRestLayoutPolicy.Visibility(!idle, bar.IdleComponents, bar.SpectrumVisible,
            false, bar.OutputDeviceVisible, bar.VolumeVisible, bar.MediaControlsVisible, bar.HideCapsuleArtwork,
            bar.FavoriteVisible && settings.QQMusicFavorite.Enabled);
        return TaskbarRestLayoutPolicy.ResolveOrder(bar.RestComponentOrder)
            .Where(c => c != TaskbarRestComponent.Performance && TaskbarRestLayoutPolicy.IsVisible(c, visibility))
            .ToList();
    }

    private static (TaskbarRestMetrics Metrics, double Leading, double Gap, double Height) Measure(
        AppSettings settings, IReadOnlyList<TaskbarRestComponent> parts, bool idle = false)
    {
        var bar = settings.TaskbarExperience;
        double height = TaskbarHorizontalLayout.HeightDip * Math.Clamp(settings.LayoutThicknessScalePercent, 70, 125) / 100;
        int bands = SpectrumPresentationPolicy.ResolveTaskbarBandCount(settings.SpectrumComponent.BandCount,
            bar.CapsuleMotionMode == CapsuleMotionMode.KineticStage, settings.SpectrumComponent.CustomTaskbarSize);
        int scale = idle ? 100 : bar.CapsuleArtworkScalePercent;
        var (leading, trailing) = TaskbarRestMetrics.Insets(parts, height, scale,
            !idle && bar.RoundedCapsuleArtwork && bar.Shape != CapsuleShape.Pill,
            idle || (bar.TaskbarCornerEnabled && !bar.ShowCornerBackground) ? 0 : 1);
        var metrics = new TaskbarRestMetrics(TaskbarRestMetrics.ResolveTaskbarDiscSize(height, scale),
            SpectrumPresentationPolicy.CalculateSurfaceWidthDip(bands, settings.SpectrumComponent.BarGapDip),
            TaskbarDensityMetrics.From(bar.Density).ButtonSize);
        double gap = TaskbarExperiencePolicy.ResolveSectionGap(bar.Density, bar.ComponentSpacingDip);
        return (metrics with { TrailingInset = trailing }, leading, gap, height);
    }

    internal static CapsulePreviewLayout Create(AppSettings settings, bool idle, double width = double.NaN,
        double availableWidth = double.PositiveInfinity, LayoutOrientationMode? effectiveOrientation = null, bool wideVertical = false)
    {
        var bar = settings.TaskbarExperience;
        var parts = VisibleParts(settings, idle);
        var orientation = settings.LayoutOrientationMode == LayoutOrientationMode.Auto
            ? effectiveOrientation : settings.LayoutOrientationMode;
        if (orientation == LayoutOrientationMode.Vertical)
        {
            if (!idle && wideVertical)
                return new([TaskbarRestComponent.Artwork, TaskbarRestComponent.MediaText], bar.RestProgressVisible, true, false);
            bool disc = !idle || parts.Contains(TaskbarRestComponent.Artwork);
            return new(disc ? [TaskbarRestComponent.Artwork] : [], false, true, idle);
        }
        bool fixedWidth = !idle && double.IsFinite(width);
        width = fixedWidth ? Math.Min(width, availableWidth) : availableWidth;
        if (parts.Count == 0 || !double.IsFinite(width))
            return new(parts, !idle && bar.RestProgressVisible, false, idle);

        // Fit the actual capsule first. A different monitor's slider limits must not change which buttons survive.
        var (metrics, leading, gap, height) = Measure(settings, parts, idle);
        if (width < height)
        {
            bool disc = width >= TaskbarRestMetrics.MinimumRecordSlotDip && parts.Contains(TaskbarRestComponent.Artwork);
            return new(disc ? [TaskbarRestComponent.Artwork] : [], false, false, idle, Trimmed: true);
        }
        int before = parts.Count;
        var fit = metrics.Fit(parts, !idle, width, leading, measuredTextWidth: 0, gap);
        if (fit.IconsOnly)
        {
            var icons = TaskbarRestLayoutPolicy.ArrangeIcons(parts,
                part => fit.PlayOnly && part == TaskbarRestComponent.MediaControls ? metrics.PlayOnlyWidth : metrics.WidthOf(part),
                idle ? width : width - 2, gap);
            parts = icons.Placements.Select(x => x.Component).ToList();
        }
        bool trimmed = before != parts.Count || fit.PlayOnly;
        double display = fixedWidth || (!idle && trimmed) ? DisplayWidth(parts, width, gap, fit.PlayOnly, bar.CapsuleArtworkScalePercent) : double.NaN;
        return new(parts, !idle && bar.RestProgressVisible && !fit.IconsOnly, false, idle, fit.PlayOnly, trimmed, display);
    }

    internal enum HoverState { Off, Vertical, Empty, NoTimeline, Tight, Ready }

    // Check the live text slot, not the enlarged illustration. Count only widgets that survived Fit.
    internal HoverState ResolveHover(AppSettings settings, bool hasTimeline, double width, double available)
    {
        if (Vertical) return HoverState.Vertical;
        var bar = settings.TaskbarExperience;
        if (!bar.HoverLayerEnabled) return HoverState.Off;
        var (metrics, leading, gap, _) = Measure(settings, Parts);
        double required = TaskbarExperiencePolicy.CalculateHoverLayerWidth(bar.HoverControls, hasTimeline, bar.Density, gap);
        if (required == 0)
            return bar.HoverControls.ProgressVisible ? HoverState.NoTimeline : HoverState.Empty;
        if (!Parts.Contains(TaskbarRestComponent.MediaText)) return HoverState.Tight;

        double capacity = double.IsFinite(width) ? Math.Min(width, available) : available;
        if (double.IsFinite(capacity))
        {
            bool playOnly = PlayOnly;
            double needed = TaskbarExperiencePolicy.CalculateRestWidth(Parts, leading, required,
                metrics.TrailingInset, gap,
                part => playOnly && part == TaskbarRestComponent.MediaControls ? metrics.PlayOnlyWidth : metrics.WidthOf(part),
                double.PositiveInfinity);
            if (needed > capacity + 0.01) return HoverState.Tight;
        }
        return HoverState.Ready;
    }

    private static double DisplayWidth(List<TaskbarRestComponent> parts, double width, double gap, bool playOnly, int artworkScale)
    {
        // The illustrated hit areas are larger than their taskbar equivalents. Keep every surviving button
        // and the title's minimum width intact, then compress the long end of the stored range into the viewbox.
        double ButtonWidth(TaskbarRestComponent part) => part switch
        {
            TaskbarRestComponent.Artwork => Math.Min(64, 54 * artworkScale / 100d) + 2,
            TaskbarRestComponent.MediaControls => playOnly ? 33 : 66,
            TaskbarRestComponent.Spectrum => 32,
            _ => 26
        };
        double required = TaskbarExperiencePolicy.CalculateRestWidth(parts,
            parts is [TaskbarRestComponent.Artwork, ..] ? 9 : 21, 60,
            parts is [.., TaskbarRestComponent.Artwork] ? 9 : 19, gap, ButtonWidth, double.PositiveInfinity);
        const double shortest = 208;
        const double min = TaskbarExperienceSettings.MinimumStoredFixedLengthDip;
        const double max = TaskbarExperienceSettings.MaximumStoredFixedLengthDip;
        // A fixed length keeps its illustrated width when a widget is switched off. Reserve more of
        // the scale for short capsules, where the number of readable title characters changes rapidly.
        double fraction = (1 - min / Math.Clamp(width, min, max)) / (1 - min / max);
        return Math.Max(required, shortest + (MaximumDisplayWidthDip - shortest) * fraction);
    }
}
