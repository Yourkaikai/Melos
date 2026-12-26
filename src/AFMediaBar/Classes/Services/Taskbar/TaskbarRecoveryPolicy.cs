namespace AFMediaBar.Classes.Services;

/// <summary>
/// 保留 Explorer 任务栏恢复状态机的重试时序和稳定样本要求。
/// Preserves the retry timing and stable-sample requirements of the Explorer taskbar recovery state machine.
/// </summary>
public static class TaskbarRecoveryPolicy
{
    /// <summary>最大恢复尝试次数。/ Maximum recovery attempts.</summary>
    public const int MaximumAttempts = 8;

    internal const uint ExplorerResponsiveTimeoutMs = 120;

    internal static bool FreshReply(long? tick, long now) =>
        tick.HasValue && now - tick.Value is >= 0 and <= ExplorerResponsiveTimeoutMs;

    /// <summary>初次恢复等待毫秒数。/ Initial recovery delay in milliseconds.</summary>
    public const int InitialDelayMilliseconds = 900;
    /// <summary>后续恢复等待毫秒数。/ Subsequent recovery delay in milliseconds.</summary>
    public const int RetryDelayMilliseconds = 600;
    /// <summary>判定任务栏稳定所需的连续样本数。/ Consecutive samples required to consider the taskbar stable.</summary>
    public const int RequiredStableSamples = 2;

    /// <summary>返回指定尝试的恢复延迟。/ Returns the recovery delay for the specified attempt.</summary>
    public static TimeSpan GetDelay(int attempt) =>
        TimeSpan.FromMilliseconds(attempt == 0 ? InitialDelayMilliseconds : RetryDelayMilliseconds);

    // A command may still be running after the UI has stopped waiting. A late completion
    // must never arm a new watch or transfer the old one to a replacement taskbar.
    internal struct SeekWatch
    {
        private TaskbarDockService.DockBinding? _target;
        private long _until;

        internal readonly bool Matches(TaskbarDockService.DockBinding target, long now) =>
            _target == target && now < _until;

        internal void Begin(TaskbarDockService.DockBinding target, long now)
        {
            _target = target;
            _until = now + (long)PanelSeekConfirmation.ConfirmationTimeout.TotalMilliseconds;
        }

        internal void Finish(long now)
        {
            if (_target.HasValue && now < _until)
                _until = now + 350;
        }
    }

    // Position, animation and media updates can all ask to reveal the same popup.
    // Only an unanswered probe should hold off the next one, and only for this binding.
    internal struct VisibilityProbe
    {
        private TaskbarDockService.DockBinding? _target;
        private long _retryAfter;
        private bool _pending;

        internal bool TryStart(TaskbarDockService.DockBinding target, long now)
        {
            if (_pending || (_target == target && now < _retryAfter)) return false;
            _target = target;
            _pending = true;
            return true;
        }

        internal void Complete(long? reply, long now)
        {
            _pending = false;
            _retryAfter = reply.HasValue ? 0 : now + RetryDelayMilliseconds;
        }
    }

    internal readonly record struct Target(string DeviceId, IntPtr Handle);

    // Several configured screens may fall back to a single primary taskbar. Creation
    // and recovery must agree on exactly one child for each distinct available tray.
    internal static Target[] ResolveTargets(IEnumerable<string> deviceIds, Func<string, IntPtr> resolve) =>
        deviceIds.Select(id => new Target(id, resolve(id)))
            .Where(target => target.Handle != IntPtr.Zero)
            .DistinctBy(target => target.Handle)
            .ToArray();

    private static bool SameAttachment(Target target, Target host) =>
        target.Handle != IntPtr.Zero && target.Handle == host.Handle &&
        string.Equals(target.DeviceId, host.DeviceId, StringComparison.OrdinalIgnoreCase);

    // Result is in the requested display order. Only -1 entries need a new native child.
    internal static int[] MatchHosts(IReadOnlyList<Target> targets, IReadOnlyList<Target> hosts)
    {
        var indices = new int[targets.Count];
        for (int i = 0; i < targets.Count; i++)
        {
            indices[i] = -1;
            for (int j = 0; j < hosts.Count; j++)
            {
                if (!SameAttachment(targets[i], hosts[j])) continue;
                indices[i] = j;
                break;
            }
        }
        return indices;
    }

    internal static bool NeedsRebuild(IReadOnlyList<Target> expected, IReadOnlyList<Target> hosted)
    {
        // If Explorer is absent, wait for a usable target instead of restarting the
        // recovery loop on every tick. When it returns, validate the children too.
        if (expected.Count == 0) return false;
        if (expected.Count != hosted.Count) return true;
        for (int i = 0; i < expected.Count; i++)
        {
            if (!SameAttachment(expected[i], hosted[i]))
                return true;
        }
        return false;
    }
}
