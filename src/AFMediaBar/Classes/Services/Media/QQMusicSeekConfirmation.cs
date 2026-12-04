namespace AFMediaBar.Classes.Services;

internal static class QQMusicSeekConfirmation
{
    internal static double Project(double seconds, DateTimeOffset updatedAt, DateTimeOffset at, bool playing, double duration)
    {
        var elapsed = playing && updatedAt != default ? Math.Max(0, (at - updatedAt).TotalSeconds) : 0;
        return Math.Clamp(seconds + elapsed, 0, duration);
    }

    internal static double ResolveOrigin(double projected, int displayed) =>
        projected >= displayed - 1 && projected <= displayed + 2 ? projected : displayed + 0.5;

    internal static bool IsConfirmed(double origin, double target, double duration, bool playing,
        DateTimeOffset dispatchedAt, DateTimeOffset previousUpdate, double actual, DateTimeOffset updatedAt,
        int sliderSteps = 0)
    {
        if (updatedAt <= previousUpdate || updatedAt < dispatchedAt - TimeSpan.FromMilliseconds(200) ||
            !double.IsFinite(actual)) return false;

        var expected = Project(target, dispatchedAt, updatedAt, playing, duration);
        var natural = Project(origin, dispatchedAt, updatedAt, playing, duration);
        var distance = target - origin;
        var moved = (actual - natural) * Math.Sign(distance);
        // QQ's native slider rounds a long recording to the nearest client pixel.
        var tolerance = sliderSteps > 0 ? Math.Max(1.75, duration / (2 * sliderSteps)) : 1.75;
        return Math.Abs(actual - expected) <= tolerance && moved >= Math.Min(0.5, Math.Abs(distance) / 2);
    }
}
