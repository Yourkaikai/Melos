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

    /// <summary>
    /// 使用 QQ 音乐底部原生时钟文本（整秒精度）作为 SMTC 滞后时的兜底确认：
    /// 要求原生时钟已落在目标投影容差内且朝目标方向产生真实位移。
    /// Fallback confirmation using QQ Music's live native footer clock (1s granularity) when Windows SMTC lags:
    /// requires the native clock to land within target tolerance and move meaningfully toward the requested target.
    /// </summary>
    internal static bool IsNativeClockConfirmed(double origin, double target, double duration, bool playing,
        DateTimeOffset dispatchedAt, int displayedSeconds, DateTimeOffset observedAt, int sliderSteps = 0)
    {
        if (displayedSeconds < 0 || !double.IsFinite(origin) || !double.IsFinite(target) || duration <= 0)
            return false;

        var displayed = Math.Clamp(displayedSeconds + 0.5, 0, duration);
        var expected = Project(target, dispatchedAt, observedAt, playing, duration);
        var natural = Project(origin, dispatchedAt, observedAt, playing, duration);
        var distance = target - origin;
        if (Math.Abs(distance) < 1.5)
            return Math.Abs(displayed - expected) <= 1.75;

        var moved = (displayed - natural) * Math.Sign(distance);
        var pixelTolerance = sliderSteps > 0 ? duration / (2.0 * sliderSteps) : 0;
        var tolerance = Math.Max(2.5, pixelTolerance + 1.0);
        return Math.Abs(displayed - expected) <= tolerance && moved >= Math.Min(1.0, Math.Abs(distance) / 2.0);
    }

    /// <summary>
    /// 判断首次点击后 QQ 音乐原生时钟是否完全停留在原播放轨迹上（常见于托盘唤醒首帧丢点击），以便在同一次跳转内自动补点一次。
    /// Determines whether QQ Music's native clock stayed on its original unseeked trajectory after the first click
    /// (typical of a tray-wakeup dropped click), indicating a safe single retry within the same seek request.
    /// </summary>
    internal static bool ShouldRetryNativeClick(double origin, double target, double duration, bool playing,
        DateTimeOffset dispatchedAt, int displayedSeconds, DateTimeOffset observedAt)
    {
        if (displayedSeconds < 0 || !double.IsFinite(origin) || !double.IsFinite(target) || duration <= 0)
            return false;
        if (Math.Abs(target - origin) < 2.5)
            return false;

        var displayed = Math.Clamp(displayedSeconds + 0.5, 0, duration);
        var expected = Project(target, dispatchedAt, observedAt, playing, duration);
        var natural = Project(origin, dispatchedAt, observedAt, playing, duration);
        return Math.Abs(displayed - natural) <= 2.2 && Math.Abs(displayed - expected) > 2.8;
    }
}
