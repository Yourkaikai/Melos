namespace AFMediaBar.Classes.Services.Layout;

/// <summary>
/// 计算媒体栏尺寸动画的流体弹簧缓动进度和当前长度，不依赖 WPF 计时器或控件。
/// Calculates fluid-spring-eased media-bar size animation progress and current length without WPF timers or controls.
/// </summary>
public static class MediaBarSizeAnimationCalculator
{
    /// <summary>Continuous spring state in DIP and DIP/second; the caller retains velocity when retargeting.</summary>
    public readonly record struct SpringFrame(double Value, double Velocity, bool IsCompleted);

    /// <summary>Adapts settling time to travel distance. Small lyric changes settle sooner than a full expansion.</summary>
    public static double ResolveDuration(double distance, bool collapsing) =>
        Math.Clamp((collapsing ? 198 : 145) + Math.Sqrt(Math.Max(0, double.IsFinite(distance) ? distance : 0)) * 8,
            collapsing ? 224 : 180, collapsing ? 374 : 318);

    /// <summary>Analytic critically damped motion: changing a target preserves position and momentum across frames.</summary>
    public static SpringFrame AdvanceSpring(double value, double velocity, double target,
        double elapsedMilliseconds, double durationMilliseconds)
    {
        if (!double.IsFinite(target)) return new SpringFrame(double.IsFinite(value) ? value : 0, 0, true);
        if (!double.IsFinite(value) || !double.IsFinite(durationMilliseconds) || durationMilliseconds <= 0)
            return new SpringFrame(target, 0, true);
        velocity = double.IsFinite(velocity) ? velocity : 0;
        double seconds = double.IsFinite(elapsedMilliseconds) ? Math.Clamp(elapsedMilliseconds / 1000, 0, 1) : 0;
        double omega = 8.2 / (durationMilliseconds / 1000);
        double offset = value - target;
        double coefficient = velocity + omega * offset;
        double decay = Math.Exp(-omega * seconds);
        double nextOffset = (offset + coefficient * seconds) * decay;
        double nextVelocity = (velocity - omega * coefficient * seconds) * decay;
        // A very near new target must not be crossed by momentum from a much longer previous journey.
        bool crosses = offset != 0 && Math.Sign(offset) != Math.Sign(nextOffset);
        if (crosses || Math.Abs(nextOffset) < 0.15 && Math.Abs(nextVelocity) < 4)
            return new SpringFrame(target, 0, true);
        return new SpringFrame(target + nextOffset, nextVelocity, false);
    }

    // 临界阻尼流体弹簧衰减常数（与 Apple iOS / Dynamic Island 流体弹簧闭式解同构）：
    // 闭式解：f(p) = (1 - (1 + ω·p)·e^(-ω·p)) / (1 - (1 + ω)·e^(-ω))
    // 1. 初速度严格为 0（f'(0) = 0），从源头消除起步瞬间的速度阶跃突冲（Cubic Ease-Out 的 f'(0) 为 3.0，
    //    第 1 帧就以 3 倍平均速度弹出，极易产生机械顿挫与生硬感）；
    // 2. 前 15% 时长平滑柔顺起飞，爬升至峰值速度并于 ~53% 时长处达到约 87% 位移，与歌词淡入（220ms P3）
    //    及悬停染色等内容展现节奏完美咬合；
    // 3. 尾部约 45% 时长以指数平滑减速，零过冲（Critically Damped），温润细腻吸附落位。
    private const double SpringOmega = 7.0;
    private const double SpringInvDenom = 1.007348545892576; // 1.0 / (1.0 - (1.0 + 7.0) * Math.Exp(-7.0))

    /// <summary>
    /// 计算流体弹簧缓动值（0 到 1）。
    /// Calculates the fluid spring eased value in the 0-1 range.
    /// </summary>
    public static double Ease(double progress)
    {
        if (progress <= 0) return 0;
        if (progress >= 1) return 1;

        var wp = SpringOmega * progress;
        return (1.0 - (1.0 + wp) * Math.Exp(-wp)) * SpringInvDenom;
    }

    /// <summary>
    /// 单帧尺寸动画结果。
    /// Result of one size-animation frame.
    /// </summary>
    public readonly record struct Frame(double Value, double Progress, bool IsCompleted);

    /// <summary>
    /// 推进一个尺寸动画帧。
    /// Advances one size-animation frame.
    /// </summary>
    /// <param name="start">起始尺寸。/ Starting size.</param>
    /// <param name="target">目标尺寸。/ Target size.</param>
    /// <param name="progress">上一帧进度，范围为 0 到 1。/ Previous progress in the 0-1 range.</param>
    /// <param name="elapsedMilliseconds">本帧经过的毫秒数。/ Elapsed milliseconds for this frame.</param>
    /// <param name="durationMilliseconds">完整动画时长；非正数或非有限值会立即完成。/ Full animation duration; non-positive or non-finite values complete immediately.</param>
    /// <returns>当前尺寸、规范化进度和完成状态。/ Current size, normalized progress, and completion state.</returns>
    public static Frame Advance(
        double start,
        double target,
        double progress,
        double elapsedMilliseconds,
        double durationMilliseconds = 220)
    {
        if (!double.IsFinite(durationMilliseconds) || durationMilliseconds <= 0)
        {
            return new Frame(target, 1, true);
        }

        var normalizedProgress = double.IsFinite(progress) ? Math.Clamp(progress, 0, 1) : 0;
        var elapsed = double.IsFinite(elapsedMilliseconds) ? Math.Max(0, elapsedMilliseconds) : 0;
        var nextProgress = Math.Clamp(
            normalizedProgress + elapsed / durationMilliseconds,
            0,
            1);

        var eased = Ease(nextProgress);
        var value = start + (target - start) * eased;
        return new Frame(value, nextProgress, nextProgress >= 1);
    }
}
