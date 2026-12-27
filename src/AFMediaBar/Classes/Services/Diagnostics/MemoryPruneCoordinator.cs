using System.Diagnostics;
using System.Windows.Threading;
using AFMediaBar.Classes.Abstractions;
using Windows.Media.Control;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 剪枝档位变化的通知参数。
/// The notification payload for a prune level change.
/// </summary>
/// <param name="Level">新的档位。/ The new level.</param>
/// <param name="Reason">这次判定的依据（可直接写进日志或人工验证）。/ The basis of this decision, ready for the log or for manual verification.</param>
public sealed class MemoryPruneLevelChangedEventArgs(MemoryPruneLevel level, string reason) : EventArgs
{
    /// <summary>新的档位。/ The new level.</summary>
    public MemoryPruneLevel Level { get; } = level;

    /// <summary>判定依据。/ The basis of the decision.</summary>
    public string Reason { get; } = reason;
}

/// <summary>
/// 后台剪枝协调器：把电源、会话、显示器与空闲信号解析成一个档位，通知每个资源所有者回收自己的东西，最后再做一次进程级回收。
/// The background prune coordinator: it resolves the power, session, display, and idle signals into one level, tells every resource owner to
/// reclaim its own things, and only then performs the process-level reclaim.
///
/// 它自己**不认识任何缓存、计时器或窗口**——那些分别属于歌词快照、来源轮询、音频采集、指标订阅与任务栏宿主，由各自的
/// <see cref="IMemoryPrunable"/> 实现释放（符合 `IMPLEMENTATION_CONSTRAINTS.md` 的所有权与依赖方向）。协调器只负责"什么时候"和"多彻底"。
/// It **knows nothing about any specific cache, timer, or window**: those belong to the lyric snapshot, the source poll, the audio capture, the
/// metrics subscriptions, and the taskbar host, each releasing its own through an <see cref="IMemoryPrunable"/> implementation, which keeps
/// ownership and dependency direction as `IMPLEMENTATION_CONSTRAINTS.md` requires. The coordinator decides only *when* and *how deeply*.
///
/// 触发时机：一个自适应周期的计时器（档位越高越慢）、电源/会话/显示器广播，以及媒体事件（播放一开始就立刻恢复到常规运行，不等到下一次轮询）。
/// It is triggered by an adaptive-period timer — slower at deeper levels — the power, session, and display broadcasts, and media events, so
/// playback starting immediately returns the process to normal operation instead of waiting for the next poll.
/// </summary>
public sealed class MemoryPruneCoordinator : IDisposable
{
    private readonly AppLogService? _log;
    private readonly PowerStateMonitor _power;
    internal PowerStateMonitor Power => _power;
    private readonly MediaSessionCatalog _catalog;
    private readonly ProcessMemoryTrimmer _trimmer;
    private readonly IMemoryPrunable[] _participants;

    /// <summary>上一次"按需回收"的时间点与后台串行回收工作状态，共同保证同一时刻只跑一次回收且绝不阻塞 UI 线程。/ When the last on-demand reclaim ran, and the serialized background worker state, keeping only one reclaim running at a time off the UI thread.</summary>
    private readonly object _trimGate = new();
    // Internal cooldowns need elapsed time only. Never compare wall time before and after clock adjustments.
    private static DateTime MonotonicNow => DateTime.UnixEpoch.AddMilliseconds(Environment.TickCount64);
    private DateTime _lastTrimUtc;
    private bool _trimWorkerActive;
    private readonly record struct LevelChange(MemoryPruneLevel Level, string Reason, int Generation);
    private LevelChange? _pendingLevel;
    private int _levelGeneration;
    private int _panelInputVersion;

    /// <summary>
    /// 启动后的那一次回收是否还在等待时机，以及负责判定的短周期计时器。
    /// Whether the post-startup reclaim is still waiting for its moment, together with the short-period timer that decides it.
    ///
    /// 之所以不复用档位评估计时器：L0 的评估周期是 30 秒，用它会让"启动后回收"落到启动后半分钟到一分钟之间，
    /// 而这段时间正是读数最难看、用户最可能去看任务管理器的时候。
    /// The level-evaluation timer is deliberately not reused: its period at L0 is thirty seconds, which would put the post-startup reclaim somewhere between
    /// half a minute and a minute after launch — exactly the stretch where the figure looks worst and the user is most likely to open Task Manager.
    /// </summary>
    private readonly Stopwatch _sinceStart = new();
    private DispatcherTimer? _startupTrimTimer;
    private bool _startupTrimPending;

    private Dispatcher? _dispatcher;
    private DispatcherTimer? _timer;
    private Func<bool>? _playbackActivityProvider;
    private PlayerPresenceProbe<PlaybackCheck>? _playbackProbe;
    private PlaybackCheck? _lastPlaybackCheck;
    private int _mediaVersion;
    private DateTime _mediaActiveAtUtc = MonotonicNow;
    private volatile MemoryPruneLevel _level = MemoryPruneLevel.None;
    private int _evaluationScheduled;
    private bool _started;
    private volatile bool _disposed;

    /// <summary>
    /// 创建后台剪枝协调器；参与者由容器注入，因此新增一个可回收的资源不需要修改本类。
    /// Creates the background prune coordinator. The participants arrive through the container, so adding one more reclaimable resource never
    /// requires touching this class.
    /// </summary>
    /// <param name="power">电源状态监听。/ The power state monitor.</param>
    /// <param name="catalog">媒体会话目录，用于判断"现在还有没有在播的东西"。/ The media session catalog, used to tell whether anything is still playing.</param>
    /// <param name="trimmer">进程级回收器。/ The process-level trimmer.</param>
    /// <param name="participants">所有可回收的参与者。/ Every reclaimable participant.</param>
    /// <param name="log">程序日志。/ The application log.</param>
    public MemoryPruneCoordinator(
        PowerStateMonitor power,
        MediaSessionCatalog catalog,
        ProcessMemoryTrimmer trimmer,
        IEnumerable<IMemoryPrunable> participants,
        AppLogService? log = null)
    {
        _power = power;
        _catalog = catalog;
        _trimmer = trimmer;
        _participants = participants.ToArray();
        _log = log;
    }

    /// <summary>当前运行中的后台剪枝协调器实例，供静态入口窗口（例如专注模式）订阅档位与触发关窗回收。/ Active coordinator instance for static-entry windows such as Focus mode to subscribe to prune levels and trigger close reclaims.</summary>
    internal static MemoryPruneCoordinator? Current { get; private set; }

    /// <summary>
    /// 注册外部播放活跃判定回调，使独立媒体源（如 AIMP、洛雪音乐、无 SMTC 网易云）播放时也被视为活跃媒体，
    /// 避免听歌过程中误触发空闲剪枝、清空缓存或放慢轮询。
    /// Registers an external playback-activity callback so standalone providers (AIMP, LX Music, non-SMTC NetEase)
    /// count as active playback and never trigger Idle cache clearing or poll throttling.
    /// </summary>
    /// <param name="provider">返回当前是否有任意媒体源正在播放的回调；传入 <see langword="null"/> 可解除注册。/ Callback returning whether any media source is currently playing, or <see langword="null"/> to clear.</param>
    public void SetPlaybackActivityProvider(Func<bool>? provider)
    {
        Volatile.Write(ref _playbackActivityProvider, provider);
        if (_started && !_disposed && _level == MemoryPruneLevel.Idle)
        {
            RequestMediaEvaluation();
        }
    }

    /// <summary>档位变化时触发（已在 UI 线程上）；任务栏宿主等非容器构造的界面据此调整自己的计时器。
    /// Raised on the UI thread when the level changes; surfaces that are not built by the container, such as the taskbar host, adjust their own
    /// timers from it.</summary>
    public event EventHandler<MemoryPruneLevelChangedEventArgs>? LevelChanged;

    /// <summary>当前已应用的档位。/ The level currently in effect.</summary>
    public MemoryPruneLevel CurrentLevel => _level;

    // A real capsule click can arrive before the two-second idle poll. Restore on
    // the UI dispatcher without querying SMTC or treating input as media playback.
    internal void ResumeOnPanelInput()
    {
        // Even while playing (level None), a pending automatic trim can evict
        // the pages a reopening card is about to touch.
        Interlocked.Increment(ref _panelInputVersion);
        if (_disposed || _level != MemoryPruneLevel.Idle ||
            _power.IsSuspended || _power.IsSessionLocked || _power.IsDisplayOff)
            return;

        _dispatcher?.VerifyAccess();
        Apply(MemoryPruneLevel.None, default);
    }

    /// <summary>参与者的名称列表，只用于诊断与人工验证。/ The participant names, used for diagnostics and manual verification only.</summary>
    public IReadOnlyList<string> ParticipantNames { get; private set; } = [];

    // A missed display-on message can leave the dock visible but pruned.
    // Only trust the power monitor's corroborating last-input sample.
    internal void RecoverMissedDisplayOn()
    {
        if (_disposed || _level != MemoryPruneLevel.DisplayOff || _power.IsSuspended ||
            _power.IsSessionLocked || _power.IsDisplayOff) return;
        _dispatcher?.VerifyAccess();
        Apply(MemoryPruneLevel.None, default);
    }

    /// <summary>
    /// 启动协调器：订阅信号、按当前档位设定评估周期并立刻评估一次。必须在 UI 线程上调用。
    /// Starts the coordinator: it subscribes to the signals, sets the evaluation period for the current level, and evaluates once. It must be called
    /// on the UI thread.
    /// </summary>
    // Windows can be constructed during host.StartAsync, before the power monitor starts.
    internal void AttachForWindowCreation()
    {
        if (!_disposed) Current = this;
    }

    private volatile bool _exiting;
    internal void BeginExit() => _exiting = true;

    public void Start()
    {
        if (_disposed || _started)
        {
            return;
        }

        _started = true;
        Current = this;
        _dispatcher = Dispatcher.CurrentDispatcher;
        _playbackProbe = new(_dispatcher, CheckPlayback, notifyUnavailable: true);
        ParticipantNames = _participants.Select(participant => participant.PruneParticipantName).ToArray();

        _timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = MemoryPrunePolicy.EvaluationIntervalFor(_level)
        };
        _timer.Tick += OnEvaluationTick;
        _timer.Start();

        _power.StateChanged += OnPowerStateChanged;
        _catalog.ConnectionChanged += RequestMediaEvaluation;
        _catalog.AnySessionOpened += OnAnySessionOpened;
        _catalog.AnySessionClosed += OnAnySessionClosed;
        _catalog.AnyPlaybackStateChanged += OnAnyPlaybackStateChanged;

        // 起始时间点定为启动时刻：程序刚起来时用户一定刚操作过，"无媒体"的计时从这一刻起算才对。
        // The clock starts at startup: the user has just interacted with something, so counting media idleness from this moment is the honest choice.
        _mediaActiveAtUtc = MonotonicNow;

        // 启动后那一次回收：等启动链安定、用户松手之后再还页面。逻辑在 MemoryTrimPolicy.ShouldTrimAfterStartup 里，这里只负责按秒问它。
        // The post-startup reclaim: pages are handed back once the startup chain has settled and the user has let go. The rule lives in
        // MemoryTrimPolicy.ShouldTrimAfterStartup; this only asks it once a second.
        _sinceStart.Restart();
        _startupTrimPending = true;
        _startupTrimTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _startupTrimTimer.Tick += OnStartupTrimTick;
        _startupTrimTimer.Start();

        _log?.Info(
            "Prune",
            $"后台剪枝已启动 / background pruning started（评估周期 period {MemoryPrunePolicy.EvaluationIntervalFor(_level).TotalSeconds:0} s；" +
            $"参与者 participants: {string.Join(", ", ParticipantNames)}）");
        Evaluate();
    }

    /// <summary>
    /// 请求一次"按需回收"：某个窗口刚关掉，或用户点了"立即压缩物理内存"。
    /// Requests one on-demand reclaim: a window has just closed, or the user clicked "compress physical memory now".
    ///
    /// 与档位评估的分工是：档位回答"系统状态允许省多少"，本方法回答"这件事刚做完，现在值得收一遍吗"。因此它带来三件东西——
    /// 5 秒节流（界面连续开关时不该每次都回收）、重入保护（同一时刻只跑一次）、以及在后台线程执行压缩和交还工作集。
    /// 手动请求绕过节流，仍遵守重入保护。
    /// It divides the work with the level evaluation like this: the level answers "how much may be saved given the system state", while this method
    /// answers "something just finished, is a reclaim worth it now". That brings three things with it: a five-second throttle, so that opening and
    /// closing panels in a row does not reclaim every time, a re-entrancy guard that allows only one reclaim at a time, and a background worker
    /// for compaction and working-set trimming. Manual requests bypass the throttle and still respect the re-entrancy guard.
    /// </summary>
    /// <param name="trigger">触发原因，决定强度与是否受节流限制。/ The trigger, which decides the strength and whether the throttle applies.</param>
    /// <returns>本次请求是否被接受（被节流或已在回收中时为 false）。/ Whether the request was accepted; false while throttled or already reclaiming.</returns>
    public bool RequestTrim(MemoryTrimTrigger trigger)
    {
        if (_exiting || _disposed || _dispatcher?.HasShutdownStarted == true || Environment.HasShutdownStarted)
        {
            return false;
        }

        var now = MonotonicNow;
        var strength = MemoryTrimPolicy.ResolveStrength(trigger);
        int input = Volatile.Read(ref _panelInputVersion);
        lock (_trimGate)
        {
            if (_trimWorkerActive)
            {
                return false;
            }

            if (!MemoryTrimPolicy.ShouldTrim(trigger, _lastTrimUtc, now))
            {
                return false;
            }

            _lastTrimUtc = now;
            _trimWorkerActive = true;
        }

        _ = Task.Run(() => RunTrimWorker(initialTrim: (trigger, strength, input)));
        return true;
    }

    /// <summary>
    /// 释放历史缓存，保留随时可能再次展开卡片所需的工作集。
    /// Drop historical caches without evicting the working set used on the next click.
    /// </summary>
    public void PruneAfterPanelIdle()
    {
        if (_disposed)
        {
            return;
        }

        foreach (var participant in _participants)
        {
            if (participant is not IPanelIdleMemoryPrunable idlePrunable)
            {
                continue;
            }

            try
            {
                idlePrunable.PruneAfterPanelIdle();
            }
            catch (Exception ex)
            {
                _log?.Warn(
                    "Prune",
                    $"浮层空闲裁剪失败 / participant '{participant.PruneParticipantName}' failed panel-idle prune: {ex.Message}");
            }
        }

        RequestTrim(MemoryTrimTrigger.PanelIdleExpired);
    }

    private void WriteTrimLog(MemoryTrimTrigger trigger, WorkingSetTrimResult result)
    {
        if (_disposed || _log is null)
        {
            return;
        }

        var reason = trigger switch
        {
            MemoryTrimTrigger.SettingsWindowClosed => "设置窗口关闭 settings window closed",
            MemoryTrimTrigger.FocusWindowClosed => "专注窗口关闭 focus window closed",
            MemoryTrimTrigger.PanelClosed => "浮层关闭 panel closed",
            MemoryTrimTrigger.PanelIdleExpired => "浮层空闲到期 panel idle expired",
            MemoryTrimTrigger.ManualRequest => "用户手动请求 manual request",
            MemoryTrimTrigger.StartupSettled => "启动已安定 post-startup",
            MemoryTrimTrigger.TaskbarHidden => "任务栏持续自动隐藏 taskbar stayed auto-hidden",
            _ => "进入空闲档 idle level entered"
        };
        var strength = result.Strength == MemoryTrimStrength.Deep ? "深度 deep" : "温和 gentle";

        _log.Info(
            "Prune",
            $"按需回收 / on-demand reclaim（{reason}，{strength}）：{result.Before.Describe()} → （{result.After.Describe()}；" +
            $"工作集已交还 working set returned={result.ReturnedWorkingSet}）");
    }

    /// <summary>
    /// 立刻按当前信号评估一次档位；档位未变化且还没到冷却时间时什么都不做。
    /// Evaluates the level from the current signals right away, doing nothing while the level is unchanged and the cooldown has not elapsed.
    /// </summary>
    public void Evaluate()
    {
        if (_disposed)
        {
            return;
        }

        var resolved = ResolvePruneLevel(
            MonotonicNow,
            ref _mediaActiveAtUtc,
            _power.UserIdle,
            _power.IsSuspended,
            _power.IsSessionLocked,
            _power.IsDisplayOff,
            Volatile.Read(ref _playbackActivityProvider),
            ReadSmtcPlayback,
            out var signals,
            LogStandalonePlaybackError);
        if (!MemoryPrunePolicy.ShouldApply(resolved, _level))
        {
            if (resolved >= MemoryPruneLevel.DisplayOff)
                UpdateEvaluationInterval(resolved);
            return;
        }

        Apply(resolved, signals);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _playbackProbe?.Dispose();
        Interlocked.Increment(ref _levelGeneration);
        lock (_trimGate)
        {
            _pendingLevel = null;
        }
        Volatile.Write(ref _playbackActivityProvider, null);
        if (ReferenceEquals(Current, this))
        {
            Current = null;
        }
        _startupTrimPending = false;
        StopStartupTrimTimer();
        if (_timer is { } timer)
        {
            timer.Stop();
            timer.Tick -= OnEvaluationTick;
            _timer = null;
        }

        _power.StateChanged -= OnPowerStateChanged;
        _catalog.ConnectionChanged -= RequestMediaEvaluation;
        _catalog.AnySessionOpened -= OnAnySessionOpened;
        _catalog.AnySessionClosed -= OnAnySessionClosed;
        _catalog.AnyPlaybackStateChanged -= OnAnyPlaybackStateChanged;
    }

    private void Apply(MemoryPruneLevel level, MemoryPruneSignals signals)
    {
        var reason = DescribeReason(level, signals);

        // 参与者先释放自己的资源，进程级回收后做：顺序反了的话，GC 与交还工作集之后参与者的缓存还活着，
        // 那些页立刻会被重新摸一遍，回收等于白做。
        // Participants release their resources first and the process-level reclaim comes last: reversed, the participants' caches would still be
        // alive when the GC runs and the working set is returned, and those pages would be touched again immediately, undoing the reclaim.
        foreach (var participant in _participants)
        {
            try
            {
                participant.Prune(level);
            }
            catch (Exception ex)
            {
                _log?.Warn("Prune", $"参与者剪枝失败 / participant '{participant.PruneParticipantName}' failed to prune: {ex.Message}");
            }
        }

        var previous = _level;
        _level = level;
        if (level >= MemoryPruneLevel.DisplayOff && _startupTrimPending)
        {
            _startupTrimPending = false;
            StopStartupTrimTimer();
        }

        // UI timers resume immediately. Even restoring process priority can wait
        // for a native counter read or working-set trim on the process lock.
        // Suspend → locked resume is one dark interval. Do not evict hot pages again on wake.
        if (MemoryPrunePolicy.NeedsProcessChange(level, previous))
            QueueProcessLevel(new(level, reason, Interlocked.Increment(ref _levelGeneration)));
        UpdateEvaluationInterval(level);
        RaiseLevelChanged(level, reason);
    }

    private void QueueProcessLevel(LevelChange change)
    {
        lock (_trimGate)
        {
            if (_disposed) return;
            if (change.Level >= MemoryPruneLevel.DisplayOff)
                _lastTrimUtc = MonotonicNow;

            // Coalesce transitions while a native call is in flight. The same
            // worker applies the latest level last, including a return to None.
            _pendingLevel = change;
            if (_trimWorkerActive) return;
            _trimWorkerActive = true;
        }

        _ = Task.Run(() => RunTrimWorker(initialTrim: null));
    }

    private void RunTrimWorker((MemoryTrimTrigger Trigger, MemoryTrimStrength Strength, int Input)? initialTrim)
    {
        var completed = false;
        try
        {
            if (initialTrim is { } trim && !_disposed)
            {
                try
                {
                    bool Current() => !_exiting && !_disposed && (trim.Trigger == MemoryTrimTrigger.ManualRequest ||
                        trim.Input == Volatile.Read(ref _panelInputVersion));
                    if (_trimmer.TrimWorkingSetIfCurrent(trim.Strength, Current) is { } result)
                        WriteTrimLog(trim.Trigger, result);
                }
                catch (Exception ex)
                {
                    // 按需回收只是"顺手省一点"，它失败绝不能让关窗路径或用户点击抛出。
                    // An on-demand reclaim only saves a little on the side, so its failure must never escape into a window-close path or a user click.
                    if (!_disposed)
                        _log?.Warn("Prune", $"按需回收失败 / on-demand reclaim failed ({trim.Trigger}): {ex.Message}");
                }
            }

            while (true)
            {
                LevelChange pending;
                lock (_trimGate)
                {
                    if (_disposed || _pendingLevel is not { } next)
                    {
                        _pendingLevel = null;
                        _trimWorkerActive = false;
                        completed = true;
                        return;
                    }

                    pending = next;
                    _pendingLevel = null;
                }

                try
                {
                    ApplyProcessLevel(pending);
                }
                catch (Exception ex)
                {
                    if (!_disposed)
                        _log?.Warn("Prune", $"进程档位调整失败 / process level change failed ({pending.Level}): {ex.Message}");
                }
            }
        }
        finally
        {
            if (!completed)
            {
                lock (_trimGate)
                {
                    _pendingLevel = null;
                    _trimWorkerActive = false;
                }
            }
        }
    }

    private void ApplyProcessLevel(LevelChange change)
    {
        bool Current() => !_exiting && !_disposed && Volatile.Read(ref _levelGeneration) == change.Generation;
        if (!Current()) return;

        MemoryReclaimResult? result = null;
        if (change.Level >= MemoryPruneLevel.DisplayOff)
        {
            _trimmer.ApplyIdleThrottling();
            result = _trimmer.ReclaimIfCurrent(change.Level, Current);
        }
        else
        {
            // Both None and Idle leave the low memory priority used while asleep.
            _trimmer.ApplyRunningPriority(idle: change.Level == MemoryPruneLevel.Idle);
            if (change.Level == MemoryPruneLevel.Idle && Current())
            {
                const MemoryTrimTrigger trigger = MemoryTrimTrigger.IdleLevelEntered;
                bool trim;
                lock (_trimGate)
                {
                    var now = MonotonicNow;
                    trim = Current() && MemoryTrimPolicy.ShouldTrim(trigger, _lastTrimUtc, now);
                    if (trim) _lastTrimUtc = now;
                }
                if (trim && _trimmer.TrimWorkingSetIfCurrent(MemoryTrimPolicy.ResolveStrength(trigger), Current) is { } idle)
                    WriteTrimLog(trigger, idle);
            }
        }

        if (Current())
            WriteLog(change.Level, change.Reason, result);
    }

    private void UpdateEvaluationInterval(MemoryPruneLevel level)
    {
        if (_timer is { } timer)
        {
            if (level == MemoryPruneLevel.Suspended || (level == MemoryPruneLevel.DisplayOff && _power.IsSessionLocked))
            {
                timer.Stop();
                return;
            }
            timer.Interval = MemoryPrunePolicy.EvaluationIntervalFor(level);
            if (!timer.IsEnabled) timer.Start();
        }
    }

    private void WriteLog(MemoryPruneLevel level, string reason, MemoryReclaimResult? reclaim)
    {
        if (_log is null)
        {
            return;
        }

        if (level == MemoryPruneLevel.None)
        {
            _log.Info("Prune", $"恢复到常规运行 / back to normal operation（{reason}）");
            return;
        }

        var message =
            $"{DescribeLevel(level)} / {reason}（{reclaim?.Before.Describe() ?? _trimmer.Capture().Describe()}）";

        if (reclaim is { } result)
        {
            message +=
                $" → （{result.After.Describe()}；" +
                $"工作集已交还 working set returned={result.EmptiedWorkingSet}，" +
                $"内存优先级 memory priority={result.MemoryPriority}，EcoQoS={result.EcoQosEnabled}）";
        }

        _log.Info("Prune", message);
    }

    private void RaiseLevelChanged(MemoryPruneLevel level, string reason)
    {
        var handler = LevelChanged;
        if (handler is null)
        {
            return;
        }

        try
        {
            handler(this, new MemoryPruneLevelChangedEventArgs(level, reason));
        }
        catch (Exception ex)
        {
            // 界面只是跟着降频，它失败不该让剪枝链断掉。
            // The interface only follows along by slowing down, so its failure must not break the prune chain.
            _log?.Warn("Prune", $"通知界面剪枝档位失败 / notifying the interface about the prune level failed: {ex.Message}");
        }
    }

    private static string DescribeLevel(MemoryPruneLevel level) => level switch
    {
        MemoryPruneLevel.Idle => "空闲剪枝 L1 / idle prune L1",
        MemoryPruneLevel.DisplayOff => "显示关闭剪枝 L2 / display-off prune L2",
        _ => "睡眠剪枝 L3 / suspend prune L3"
    };

    private static string DescribeReason(MemoryPruneLevel level, MemoryPruneSignals signals)
    {
        var causes = new List<string>();
        if (signals.IsSuspended)
        {
            causes.Add("系统睡眠 suspending");
        }

        if (signals.IsSessionLocked)
        {
            causes.Add("会话锁定 session locked");
        }

        if (signals.IsDisplayOff)
        {
            causes.Add("显示器关闭 display off");
        }

        if (level == MemoryPruneLevel.Idle)
        {
            causes.Add(
                $"无媒体 media idle {signals.SinceLastMedia.TotalMinutes:0.0} min ≥ " +
                $"{MemoryPrunePolicy.MediaIdleThreshold.TotalMinutes:0} min");
            causes.Add(
                $"用户空闲 user idle {signals.UserIdle.TotalMinutes:0.0} min ≥ " +
                $"{MemoryPrunePolicy.UserIdleThreshold.TotalMinutes:0} min");
        }

        return causes.Count == 0 ? "有媒体或用户操作 media or user activity present" : string.Join("；", causes);
    }

    internal static bool? DetectPlaybackActive(
        Func<bool>? playbackActivityProvider,
        Func<bool?> smtcPlaybackDetector,
        Action<Exception>? onExternalError = null)
    {
        if (playbackActivityProvider is not null)
        {
            try
            {
                if (playbackActivityProvider())
                {
                    return true;
                }
            }
            catch (Exception ex)
            {
                onExternalError?.Invoke(ex);
            }
        }

        return smtcPlaybackDetector();
    }

    internal static MemoryPruneLevel ResolvePruneLevel(
        DateTime nowUtc,
        ref DateTime mediaActiveAtUtc,
        TimeSpan userIdle,
        bool isSuspended,
        bool isSessionLocked,
        bool isDisplayOff,
        Func<bool>? playbackActivityProvider,
        Func<bool?> smtcPlaybackDetector,
        out MemoryPruneSignals signals,
        Action<Exception>? onExternalError = null)
    {
        // BUG-622. Power broadcasts run inside the window procedure. These levels
        // outrank playback, so neither the provider nor the Windows catalog is needed.
        var active = isSuspended || isSessionLocked || isDisplayOff
            ? false
            : DetectPlaybackActive(playbackActivityProvider, smtcPlaybackDetector, onExternalError);
        if (active == true)
        {
            mediaActiveAtUtc = nowUtc;
        }

        signals = new MemoryPruneSignals(
            isSuspended,
            isSessionLocked,
            isDisplayOff,
            // A pending check prevents Idle without resetting the five-minute clock on every poll.
            active is null ? TimeSpan.Zero : nowUtc - mediaActiveAtUtc,
            userIdle);

        return MemoryPrunePolicy.Resolve(signals);
    }

    private void LogStandalonePlaybackError(Exception ex) =>
        _log?.Warn("Prune", $"读取独立播放状态失败 / reading standalone playback status failed: {ex.Message}");

    internal sealed record PlaybackCheck(int Version, int Connection, long Started, bool? Active);

    // Unselected and filtered-out sessions still protect playback. Only this
    // single-flight worker reads their native state, using the existing manager.
    private PlaybackCheck CheckPlayback()
    {
        int version = Volatile.Read(ref _mediaVersion), connection = _catalog.ConnectionVersion;
        return new(version, connection, Stopwatch.GetTimestamp(), DetectSmtcPlayback(version, connection));
    }

    private bool? ReadSmtcPlayback()
    {
        // An empty, ready catalog is conclusive, including during the first
        // connection. No native read or worker is needed on the idle timer.
        if (_catalog.TryGetSnapshot(out var sessions) && sessions.Length == 0)
        {
            _lastPlaybackCheck = new(Volatile.Read(ref _mediaVersion), _catalog.ConnectionVersion, Stopwatch.GetTimestamp(), false);
            return false;
        }

        _lastPlaybackCheck = _playbackProbe?.Read(Evaluate, IsCurrentPlaybackCheck);
        if (_lastPlaybackCheck is not null) return RecentSmtcPlayback();

        // While checking, keep an existing Idle level only if the user is still
        // idle. A timeout ends the wait and reports unknown, which restores None.
        return _level == MemoryPruneLevel.Idle && _playbackProbe?.IsPending == true ? false : null;
    }

    private bool IsCurrentPlaybackCheck(PlaybackCheck check) =>
        check.Version == Volatile.Read(ref _mediaVersion) && check.Connection == _catalog.ConnectionVersion;

    private bool? RecentSmtcPlayback() =>
        _lastPlaybackCheck is { } last && IsCurrentPlaybackCheck(last) &&
        Stopwatch.GetElapsedTime(last.Started) < MemoryPrunePolicy.EvaluationInterval
            ? last.Active : null;

    private bool? DetectSmtcPlayback(int version, int connection)
    {
        if (!_catalog.TryGetSnapshot(out var sessions)) return null;

        bool? result = false;
        foreach (var session in sessions)
        {
            if (_disposed || version != Volatile.Read(ref _mediaVersion) || connection != _catalog.ConnectionVersion)
                return null;
            if (!MediaSessionGuard.IsUsable(session))
            {
                continue;
            }

            try
            {
                var active = MediaSessionGuard.ReadPlaying(session);
                if (active == true) return true;
                if (active is null) result = null;
            }
            catch (Exception ex)
            {
                _log?.Warn("Prune", $"读取播放状态失败 / reading the playback status failed: {ex.Message}");
                result = null;
            }
        }

        return result;
    }

    private void OnEvaluationTick(object? sender, EventArgs e) => Evaluate();

    /// <summary>
    /// 每秒问一次"启动后那一次回收到时候了吗"，到点就执行并自停。
    /// Asks once a second whether the post-startup reclaim is due, then runs it and stops itself.
    ///
    /// 判定为假时唯一要做的事就是继续等，因此这个计时器只在启动后的一小段时间内存在；一旦执行（或协调器被释放）它立刻停止，
    /// 不会变成一个常驻的每秒唤醒源。
    /// While the decision is false the only thing to do is keep waiting, so this timer exists only for a short stretch after startup; it stops the moment the
    /// reclaim runs — or the coordinator is disposed — and never turns into a resident once-a-second wakeup.
    /// </summary>
    private void OnStartupTrimTick(object? sender, EventArgs e)
    {
        if (_disposed || !_startupTrimPending)
        {
            StopStartupTrimTimer();
            return;
        }

        if (!MemoryTrimPolicy.ShouldTrimAfterStartup(_sinceStart.Elapsed, _power.UserIdle, _level == MemoryPruneLevel.None))
        {
            return;
        }

        _startupTrimPending = false;
        StopStartupTrimTimer();
        // The media cache already tells us about active playback. Do not do a synchronous
        // cross-process session query here or empty an actively rendering player's pages.
        if (DetectPlaybackActive(Volatile.Read(ref _playbackActivityProvider), RecentSmtcPlayback, LogStandalonePlaybackError) == false)
            RequestTrim(MemoryTrimTrigger.StartupSettled);
    }

    private void StopStartupTrimTimer()
    {
        if (_startupTrimTimer is { } timer)
        {
            timer.Stop();
            timer.Tick -= OnStartupTrimTick;
            _startupTrimTimer = null;
        }
    }

    private void OnPowerStateChanged(object? sender, EventArgs e)
    {
        Interlocked.Increment(ref _mediaVersion);
        Evaluate();
    }

    private void OnAnySessionOpened(MediaSession session) => RequestMediaEvaluation();

    private void OnAnySessionClosed(MediaSession session) => RequestMediaEvaluation();

    private void OnAnyPlaybackStateChanged(
        MediaSession session,
        GlobalSystemMediaTransportControlsSessionPlaybackInfo playbackInfo) => RequestMediaEvaluation();

    /// <summary>
    /// 请求一次由媒体事件触发的评估。播放状态变化可能很密集，因此先合并：同一时刻只排一次回调，之后的请求直接丢弃。
    /// Requests one media-triggered evaluation. Playback state changes can be dense, so they are coalesced: only one callback is queued at a time
    /// and later requests are dropped.
    /// </summary>
    private void RequestMediaEvaluation()
    {
        Interlocked.Increment(ref _mediaVersion);
        if (_disposed || _dispatcher is not { } dispatcher ||
            Interlocked.Exchange(ref _evaluationScheduled, 1) != 0)
        {
            return;
        }

        try
        {
            dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                Interlocked.Exchange(ref _evaluationScheduled, 0);
                Evaluate();
            }));
        }
        catch (Exception ex)
        {
            Interlocked.Exchange(ref _evaluationScheduled, 0);
            _log?.Warn("Prune", $"投递媒体事件评估失败 / dispatching the media-triggered evaluation failed: {ex.Message}");
        }
    }
}
