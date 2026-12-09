using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Services.Audio;
using WindowsMediaController;
using static WindowsMediaController.MediaManager;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 维护当前媒体来源选择、自动跟随和浏览器会话重建缓冲。
/// Maintains the selected source, auto-follow behavior, and the browser session recreation grace period.
/// </summary>
public sealed class MediaSessionSelectionService : IDisposable, IMemoryPrunable
{
    private static readonly TimeSpan AutoSwitchGracePeriod = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MissingSessionGracePeriod = TimeSpan.FromSeconds(3);

    /// <summary>常规刷新周期。计时器只在自动切换或会话重建的宽限期内运行，因此这是"正在挣扎着切源"时的节奏。
    /// The ordinary refresh period. The timer only runs inside the auto-switch or session-recreation grace period, so this is the cadence while a
    /// switch is being resolved.</summary>
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromMilliseconds(200);

    /// <summary>剪枝后的刷新周期：宽限期是按时间戳判定的，放慢只是让恢复得晚一点，不会漏掉切换。
    /// The refresh period while pruned: the grace periods are decided from timestamps, so slowing down only delays the resolution instead of losing it.</summary>
    private static readonly TimeSpan PrunedRefreshInterval = TimeSpan.FromSeconds(1);
    private readonly MediaSessionCatalog _catalog;
    private readonly RunningPlayerDiagnosticService? _diagnosticService;
    private readonly MediaSourceProcessResolver? _processResolver;
    private readonly DispatcherTimer _timer;
    private string? _pendingAutoSwitchKey;
    private DateTime _pendingAutoSwitchSinceUtc;
    private DateTime _missingSessionSinceUtc;
    private bool _isDisposed;

    public string? SelectedKey { get; private set; }
    public string? SelectedSourceId { get; private set; }

    /// <summary>
    /// 当前选择是否来自用户的明确动作（源菜单），而不是自动跟随挑的。
    ///
    /// 自动跟随必须尊重它：此前它不认识这个区别，于是用户手动选的来源会在约一秒后被"有别的来源在播"抢回去，
    /// 而从浏览器切走之后又永远回不来——同一个根因的两个表现。会话消失或用户再选一次时它会回到 false。
    /// Whether the current selection came from an explicit user action, the source menu, rather than from auto-follow.
    ///
    /// Auto-follow has to respect it: it used to have no idea about the difference, so a source the user picked by hand was taken back about a second later by
    /// "another source is playing", while switching away from a browser could never be undone — two faces of one cause. It returns to false when that session
    /// disappears or the user picks again.
    /// </summary>
    public bool IsManualSelection { get; private set; }

    public event Action? RefreshRequested;

    /// <summary>
    /// 创建会话选择状态机，并使用共享目录提供焦点会话与刷新信号。
    /// Creates the session-selection state machine using the shared catalog for focused sessions and refresh signals.
    /// </summary>
    public MediaSessionSelectionService(
        MediaSessionCatalog catalog,
        RunningPlayerDiagnosticService? diagnosticService = null,
        MediaSourceProcessResolver? processResolver = null)
    {
        _catalog = catalog;
        _diagnosticService = diagnosticService;
        _processResolver = processResolver;
        _timer = new DispatcherTimer(DispatcherPriority.Background, Application.Current.Dispatcher)
        {
            Interval = RefreshInterval
        };
        _timer.Tick += OnTimerTick;
    }

    /// <summary>
    /// 在给定稳定会话集合中建立手动选择；键不存在时不改变当前状态。
    /// Establishes a manual selection within the supplied stable session set without changing state for an unknown key.
    /// </summary>
    public bool Select(string key, IReadOnlyList<MediaSession> sessions)
    {
        var selected = sessions.FirstOrDefault(session =>
            MediaSessionGuard.IsUsable(session) &&
            string.Equals(session.Id, key, StringComparison.Ordinal));
        if (selected is null)
        {
            return false;
        }

        ClearPendingAutoSwitch();
        ClearMissingSession();
        SelectedKey = selected.Id;
        SelectedSourceId = MediaSessionGuard.GetSourceId(selected);
        IsManualSelection = true;
        return true;
    }

    /// <summary>
    /// 按手动选择、宽限期和系统焦点优先级解析当前会话，并且只返回仍可读取的会话；全部会话已关闭时返回空值。
    /// Resolves the current session using manual selection, grace-period, and system-focus precedence, returning only a
    /// still-readable session and null when every session has been closed.
    /// </summary>
    public MediaSession? Resolve(IReadOnlyList<MediaSession> sessions, bool allowBrowserAutoFollow = false)
    {
        var selected = sessions.FirstOrDefault(session =>
            MediaSessionGuard.IsUsable(session) &&
            string.Equals(session.Id, SelectedKey, StringComparison.Ordinal));
        if (selected is not null)
        {
            if (_missingSessionSinceUtc != default)
            {
                Debug.WriteLine($"[MediaSessionSelection] Browser source recovered: {SelectedSourceId}");
            }

            SelectedSourceId = MediaSessionGuard.GetSourceId(selected);
            ClearMissingSession();
            return selected;
        }

        var restored = FindRestoredSession(sessions);
        if (restored is not null)
        {
            SelectedKey = restored.Id;
            SelectedSourceId = MediaSessionGuard.GetSourceId(restored);
            Debug.WriteLine($"[MediaSessionSelection] Browser source recreated: {SelectedSourceId}");
            ClearMissingSession();
            return restored;
        }

        if (TryHoldMissingSession())
        {
            return null;
        }

        ClearPendingAutoSwitch();
        ClearMissingSession();
        // 重新选择只在"音乐来源"里挑（媒体条只管音乐，浏览器页面音频永不接管——
        // 用户 2026-09-25 定策）：优先"宣称可信"的播放中会话（时间轴仍在佐证），聚焦会话兜底；
        // 真正的背景音乐不该输给一个停播后仍谎报 Playing、时间轴死在 0:00 的浏览器页面。
        // 全部会话都是浏览器时返回 null，媒体条显示未连接而不是被页面音频占据。
        // Re-selection picks among music sources only (the bar manages music; browser page audio never takes
        // over — the user's 2026-09-25 ruling): sessions with a trusted playing claim first, the focused
        // session as the fallback; real background music must not lose to a browser page claiming Playing
        // with a timeline dead at 0:00. When every session is a browser, return null so the bar shows its
        // disconnected state instead of being occupied by page audio.
        var now = DateTimeOffset.UtcNow;
        var focused = _catalog.GetFocusedSession();
        HashSet<string>? activeAudioProcesses = null;
        var candidates = sessions.Select(session =>
        {
            var usable = MediaSessionGuard.IsUsable(session);
            var sourceId = usable ? MediaSessionGuard.GetSourceId(session) : string.Empty;
            usable = usable && !IsExcludedFromAutomaticSelection(session, sourceId);
            return new AutomaticSelectionCandidate(
                usable,
                usable && MediaSourceKindPolicy.IsBrowser(sourceId),
                usable && IsPlayingClaimTrusted(session, now, ref activeAudioProcesses),
                usable && IsPlayingClaimed(session),
                usable && focused is not null && string.Equals(session.Id, focused.Id, StringComparison.Ordinal));
        }).ToArray();

        var selectedIndex = ResolveAutomaticIndex(candidates, allowBrowserAutoFollow);
        selected = selectedIndex >= 0 ? sessions[selectedIndex] : null;
        if (selected is null)
        {
            SelectedKey = null;
            SelectedSourceId = null;
            IsManualSelection = false;
            return null;
        }

        SelectedKey = selected.Id;
        SelectedSourceId = MediaSessionGuard.GetSourceId(selected);

        // 走到这里说明当前选择已经不存在，这一份是**自动**挑的，因此自动跟随可以继续接管它。
        // Reaching this point means the previous selection no longer exists and this one was picked **automatically**, so auto-follow may keep managing it.
        IsManualSelection = false;
        return selected;
    }

    /// <summary>
    /// 自动选择会话的候选信号（供纯策略判定与单元测试复用）。
    /// Candidate signals used by automatic session selection and unit tests.
    /// </summary>
    internal readonly record struct AutomaticSelectionCandidate(
        bool IsUsable,
        bool IsBrowser,
        bool IsPlayingTrusted,
        bool IsPlayingClaimed,
        bool IsFocused);

    /// <summary>
    /// 自动选择顺序：
    /// 1. 桌面音乐播放器（含 YouTube Music / Apple Music / 网易云 / QQ 音乐等专用音乐 PWA）正在播放时永远优先：时间轴新鲜的播放中（焦点优先）→ 宣称播放中；
    /// 2. 开启 <paramref name="allowBrowserAutoFollow"/> 且桌面播放器均处于暂停/空闲时，允许时间轴新鲜且正在播放的浏览器会话自动接管；
    /// 3. 关闭 <paramref name="allowBrowserAutoFollow"/> 时（默认），任意桌面音乐播放器（含暂停态）都优先于普通浏览器；仅当系统中没有任何桌面音乐播放器会话时，才自动连接时间轴新鲜且正在播放的浏览器会话；
    /// 4. 已暂停或时间轴冻结在 0:00 的浏览器标签页永不自动连接。
    /// Automatic selection order:
    /// 1. Playing desktop music players (and dedicated music PWAs) always win first.
    /// 2. When <paramref name="allowBrowserAutoFollow"/> is enabled and all desktop players are paused/idle, a fresh actively playing browser session wins.
    /// 3. By default (<paramref name="allowBrowserAutoFollow"/> = false), desktop music players always beat generic browsers; a fresh playing browser auto-connects only when no desktop music player exists.
    /// 4. Paused or stale 0:00 browser tabs are never auto-selected.
    /// </summary>
    internal static int ResolveAutomaticIndex(
        IReadOnlyList<AutomaticSelectionCandidate> candidates,
        bool allowBrowserAutoFollow = false)
    {
        var hasMusicPlayer = false;
        var firstFreshPlayingMusic = -1;
        var focusedMusic = -1;
        var firstClaimedPlayingMusic = -1;
        var firstUsableMusic = -1;

        var focusedFreshPlayingBrowser = -1;
        var firstFreshPlayingBrowser = -1;

        for (var i = 0; i < candidates.Count; i++)
        {
            var candidate = candidates[i];
            if (!candidate.IsUsable)
            {
                continue;
            }

            if (!candidate.IsBrowser)
            {
                hasMusicPlayer = true;
                if (candidate.IsPlayingTrusted)
                {
                    if (candidate.IsFocused)
                    {
                        return i;
                    }

                    if (firstFreshPlayingMusic < 0)
                    {
                        firstFreshPlayingMusic = i;
                    }
                }

                if (candidate.IsFocused && focusedMusic < 0)
                {
                    focusedMusic = i;
                }

                if (candidate.IsPlayingClaimed && firstClaimedPlayingMusic < 0)
                {
                    firstClaimedPlayingMusic = i;
                }

                if (firstUsableMusic < 0)
                {
                    firstUsableMusic = i;
                }
            }
            else if (candidate.IsPlayingTrusted)
            {
                if (candidate.IsFocused && focusedFreshPlayingBrowser < 0)
                {
                    focusedFreshPlayingBrowser = i;
                }

                if (firstFreshPlayingBrowser < 0)
                {
                    firstFreshPlayingBrowser = i;
                }
            }
        }

        var freshPlayingBrowser = focusedFreshPlayingBrowser >= 0 ? focusedFreshPlayingBrowser : firstFreshPlayingBrowser;

        if (hasMusicPlayer)
        {
            if (firstFreshPlayingMusic >= 0) return firstFreshPlayingMusic;
            if (firstClaimedPlayingMusic >= 0) return firstClaimedPlayingMusic;
            if (allowBrowserAutoFollow && freshPlayingBrowser >= 0) return freshPlayingBrowser;
            if (focusedMusic >= 0) return focusedMusic;
            return firstUsableMusic;
        }

        return freshPlayingBrowser;
    }

    /// <summary>
    /// 在自动跟随模式下尝试切换到正在播放的会话，并报告选择是否变化。
    ///
    /// 判定本身在 <see cref="MediaAutoSwitchPolicy"/> 里（可单元测试），这里只负责把状态映射成信号、并按判定结果启动计时器或改选择。
    /// Attempts to follow a playing session in automatic mode and reports whether the selection changed.
    ///
    /// The decision itself lives in <see cref="MediaAutoSwitchPolicy"/> so that it can be unit-tested; this method only maps state into signals and then starts
    /// the timer or changes the selection according to the decision.
    /// </summary>
    public bool TryAutoSwitchToPlaying(
        IReadOnlyList<MediaSession> sessions,
        bool? observedCurrentPlaying = null,
        bool allowBrowserAutoFollow = false)
    {
        var now = DateTimeOffset.UtcNow;
        var current = sessions.FirstOrDefault(session =>
            MediaSessionGuard.IsUsable(session) &&
            string.Equals(session.Id, SelectedKey, StringComparison.Ordinal));

        // 当前会话的"播放中"宣称要过时效核验：仍在播 = 时间轴佐证下宣称可信；
        // 宣称 Playing 但时间轴死了 = 浏览器停播谎报，当作"没在播"参与后续判定。
        // The current session's playing claim is verified for freshness: still playing = claim trusted behind a
        // fresh timeline; claiming Playing with a dead timeline = the browser's stopped-page lie, treated as
        // "not playing" for everything below.
        HashSet<string>? activeAudioProcesses = null;
        var currentClaimed = observedCurrentPlaying ?? (current is not null && IsPlayingClaimed(current));
        var currentTrusted = observedCurrentPlaying ?? (current is not null && IsPlayingClaimTrusted(current, now, ref activeAudioProcesses));

        // 候选只认"宣称可信"的播放中会话（桌面音乐播放器永远优先于浏览器；同类别中取时间轴最新的）；
        // 默认关闭浏览器自动跟随时，浏览器会话没有接管资格（除非所有可用会话均仅为浏览器），防止网页视频抢走音乐栏。
        // Candidates must have a trusted playing claim (desktop music players always outrank browsers; newest timeline wins within each tier).
        // By default browsers carry no takeover rights unless AutoFollowBrowserMedia is enabled or every usable session is a browser.
        MediaSession? musicReplacement = null;
        var newestMusicTimeline = DateTimeOffset.MinValue;
        MediaSession? browserReplacement = null;
        var newestBrowserTimeline = DateTimeOffset.MinValue;
        var browsersOnly = current is not null && IsBrowserSource(MediaSessionGuard.GetSourceId(current)) &&
            sessions.All(s => !MediaSessionGuard.IsUsable(s) ||
                IsBrowserSource(MediaSessionGuard.GetSourceId(s)) ||
                IsExcludedFromAutomaticSelection(s, MediaSessionGuard.GetSourceId(s)));
        foreach (var candidate in sessions)
        {
            if (!MediaSessionGuard.IsUsable(candidate) ||
                (current is not null && ReferenceEquals(candidate, current)) ||
                IsExcludedFromAutomaticSelection(candidate, MediaSessionGuard.GetSourceId(candidate)) ||
                !IsPlayingClaimTrusted(candidate, now, ref activeAudioProcesses))
            {
                continue;
            }

            var isBrowser = IsBrowserSource(MediaSessionGuard.GetSourceId(candidate));
            if (isBrowser && !allowBrowserAutoFollow && !browsersOnly)
            {
                continue;
            }

            var updated = TryGetTimelineLastUpdated(candidate);
            if (isBrowser)
            {
                if (updated >= newestBrowserTimeline)
                {
                    newestBrowserTimeline = updated;
                    browserReplacement = candidate;
                }
            }
            else if (updated >= newestMusicTimeline)
            {
                newestMusicTimeline = updated;
                musicReplacement = candidate;
            }
        }

        var replacement = musicReplacement ?? browserReplacement;

        var decision = MediaAutoSwitchPolicy.Resolve(new MediaAutoSwitchSignals(
            CurrentExists: current is not null,
            CurrentIsPlaying: currentTrusted,
            CurrentPlayingClaimIsStale: currentClaimed && !currentTrusted,
            CurrentIsBrowserSource: current is not null && IsBrowserSource(MediaSessionGuard.GetSourceId(current)),
            IsManualSelection: IsManualSelection,
            HasPlayingReplacement: replacement is not null,
            ReplacementMatchesPending: replacement is not null &&
                                       string.Equals(_pendingAutoSwitchKey, replacement.Id, StringComparison.Ordinal),
            SincePending: DateTime.UtcNow - _pendingAutoSwitchSinceUtc,
            GracePeriod: AutoSwitchGracePeriod,
            BrowserOnlyReplacement: browsersOnly && replacement is not null));

        switch (decision)
        {
            case MediaAutoSwitchDecision.WaitForGrace:
                if (!string.Equals(_pendingAutoSwitchKey, replacement!.Id, StringComparison.Ordinal))
                {
                    _pendingAutoSwitchKey = replacement.Id;
                    _pendingAutoSwitchSinceUtc = DateTime.UtcNow;
                }

                _timer.Start();
                return false;

            case MediaAutoSwitchDecision.Switch:
                ClearPendingAutoSwitch();
                SelectedKey = replacement!.Id;
                SelectedSourceId = MediaSessionGuard.GetSourceId(replacement);

                // 切换之后这一份是自动挑的：用户没有参与，自动跟随继续对它负责。
                // After a switch this selection is automatic: the user took no part in it, so auto-follow keeps managing it.
                IsManualSelection = false;
                return true;

            default:
                // 当前会话不存在时，仍要维持"会话临时缺失"的宽限：浏览器会话重建期间媒体栏不该跳到别的来源。
                // While the current session is missing the missing-session grace still has to be maintained: the bar must not jump to another source while a
                // browser session is being recreated.
                if (current is null && IsMissingSessionGraceActive)
                {
                    _timer.Start();
                }
                else
                {
                    ClearPendingAutoSwitch();
                }

                return false;
        }
    }

    public bool IsMissingSessionGraceActive =>
        _missingSessionSinceUtc != default &&
        DateTime.UtcNow - _missingSessionSinceUtc < MissingSessionGracePeriod &&
        IsBrowserSource(SelectedSourceId ?? string.Empty);

    /// <summary>
    /// 在浏览器会话暂时消失时启动或维持恢复缓冲。
    /// Starts or maintains the recovery grace period while a browser session is temporarily missing.
    /// </summary>
    public bool TryHoldMissingSession()
    {
        if (!IsBrowserSource(SelectedSourceId ?? string.Empty))
        {
            return false;
        }

        if (_missingSessionSinceUtc == default)
        {
            _missingSessionSinceUtc = DateTime.UtcNow;
            Debug.WriteLine($"[MediaSessionSelection] Holding missing browser source: {SelectedSourceId}");
        }

        if (DateTime.UtcNow - _missingSessionSinceUtc >= MissingSessionGracePeriod)
        {
            Debug.WriteLine($"[MediaSessionSelection] Missing browser source grace expired: {SelectedSourceId}");
            return false;
        }

        _timer.Start();
        return true;
    }

    /// <summary>
    /// 清除手动选择和相关宽限状态，使后续解析恢复自动跟随。
    /// Clears manual selection and its grace state so subsequent resolution returns to automatic following.
    /// </summary>
    public void ClearSelection()
    {
        SelectedKey = null;
        SelectedSourceId = null;
        IsManualSelection = false;
        ClearPendingAutoSwitch();
        ClearMissingSession();
    }

    /// <summary>参与者名称，只用于诊断。/ Participant name, used for diagnostics only.</summary>
    public string PruneParticipantName => "session-selection";

    /// <summary>
    /// 放慢或恢复刷新周期。这个计时器本身只在自己的宽限期内运行（平时是停的），因此剪枝对它做的只是"每秒看一次"而不是"每秒看五次"：
    /// 它的状态机完全按时间戳判定，放慢只影响恰好卡在宽限期里的那一次切换早几百毫秒还是晚几百毫秒被发现。
    /// Slows down or restores the refresh period. This timer only runs inside its own grace period — it is stopped the rest of the time — so pruning
    /// only changes five looks per second into one, and since the state machine decides everything from timestamps, the only effect is that a switch
    /// caught mid-grace-period is noticed a few hundred milliseconds later.
    /// </summary>
    /// <param name="level">目标档位。/ The target level.</param>
    public void Prune(MemoryPruneLevel level)
    {
        if (_isDisposed)
        {
            return;
        }

        var interval = level == MemoryPruneLevel.None ? RefreshInterval : PrunedRefreshInterval;
        if (_timer.Interval != interval)
        {
            _timer.Interval = interval;
        }
    }

    /// <summary>
    /// 停止选择计时器并阻止后续刷新请求。
    /// Stops selection timers and prevents subsequent refresh requests.
    /// </summary>
    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        _timer.Stop();
        _timer.Tick -= OnTimerTick;
    }

    private MediaSession? FindRestoredSession(IReadOnlyList<MediaSession> sessions) =>
        IsMissingSessionGraceActive
            ? sessions.FirstOrDefault(session => IsSameBrowserSource(
                MediaSessionGuard.GetSourceId(session),
                SelectedSourceId ?? string.Empty))
            : null;

    private void ClearPendingAutoSwitch()
    {
        _pendingAutoSwitchKey = null;
        _pendingAutoSwitchSinceUtc = default;
        if (!IsMissingSessionGraceActive)
        {
            _timer.Stop();
        }
    }

    private void ClearMissingSession()
    {
        _missingSessionSinceUtc = default;
        if (string.IsNullOrEmpty(_pendingAutoSwitchKey))
        {
            _timer.Stop();
        }
    }

    private void OnTimerTick(object? sender, EventArgs e)
    {
        if (_isDisposed)
        {
            _timer.Stop();
            return;
        }

        RefreshRequested?.Invoke();
    }

    /// <summary>会话是否宣称"播放中"（只读 SMTC 状态，不做时效核验）。
    /// Whether the session claims "playing" (raw SMTC status, no freshness verification).</summary>
    private static bool IsPlayingClaimed(MediaSession session)
    {
        // 会话可能在本方法执行期间被第三方库关闭，读取失败一律按“未播放”处理。
        // The third-party library may close the session while this method runs, so every read failure means "not playing".
        if (!MediaSessionGuard.IsUsable(session))
        {
            return false;
        }

        try
        {
            return session.ControlSession.GetPlaybackInfo().PlaybackStatus ==
                Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
        }
        catch
        {
            return false;
        }
    }

    internal static bool IsSessionPlayingFresh(MediaSession session, DateTimeOffset now) =>
        IsPlayingClaimed(session) &&
        MediaPlaybackClaimPolicy.IsTimelineFresh(TryGetTimelineLastUpdated(session), now);

    /// <summary>"播放中"宣称是否可信：宣称本身成立，且时间轴在新鲜窗口内仍在佐证；
    /// 对从未上报时间轴的非浏览器桌面音乐播放器（如默认配置下的 foobar2000），
    /// 结合系统 WASAPI 活动音频会话核验其是否正在真实出声，同时保持浏览器谎报拦截不被放宽。
    /// Whether a playing claim is trusted: backed by a fresh timeline, or — for non-browser desktop music
    /// players that never report SMTC timeline properties (such as stock foobar2000) — corroborated by an
    /// active WASAPI audio session for that player's process, without relaxing browser stale-claim filtering.</summary>
    private bool IsPlayingClaimTrusted(MediaSession session, DateTimeOffset now, ref HashSet<string>? activeAudioProcesses)
    {
        if (!IsPlayingClaimed(session))
        {
            return false;
        }

        var (lastUpdated, durationSeconds) = TryGetTimelineInfo(session);
        if (MediaPlaybackClaimPolicy.IsTimelineFresh(lastUpdated, now))
        {
            return true;
        }

        var sourceId = MediaSessionGuard.GetSourceId(session);
        var isBrowser = IsBrowserSource(sourceId);
        if (isBrowser || !MediaPlaybackClaimPolicy.IsUnsetTimelineTimestamp(lastUpdated) || durationSeconds > 0 || string.IsNullOrWhiteSpace(sourceId))
        {
            return false;
        }

        var hasActiveAudio = HasActiveAudioSessionForSource(sourceId, ref activeAudioProcesses);
        return MediaPlaybackClaimPolicy.IsPlayingClaimTrusted(
            claimedPlaying: true,
            timelineLastUpdated: lastUpdated,
            durationSeconds: durationSeconds,
            isBrowser: isBrowser,
            hasActiveAudioSession: hasActiveAudio,
            now: now);
    }

    private bool HasActiveAudioSessionForSource(string sourceId, ref HashSet<string>? activeAudioProcesses)
    {
        if (_diagnosticService is null)
        {
            return false;
        }

        activeAudioProcesses ??= new HashSet<string>(
            _diagnosticService.GetActiveAudioProcessNames(),
            StringComparer.OrdinalIgnoreCase);
        if (activeAudioProcesses.Count == 0)
        {
            return false;
        }

        var resolver = _processResolver ?? new MediaSourceProcessResolver();
        foreach (var processName in resolver.ResolveProcessNames(sourceId))
        {
            if (activeAudioProcesses.Contains(processName))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>读取时间轴最后更新时间；会话读取失败时返回默认零值（= 从未佐证）。
    /// Reads the timeline's last update; a failed read returns the default zero value (= never backed).</summary>
    private static DateTimeOffset TryGetTimelineLastUpdated(MediaSession session) =>
        TryGetTimelineInfo(session).LastUpdated;

    private static (DateTimeOffset LastUpdated, double DurationSeconds) TryGetTimelineInfo(MediaSession session)
    {
        try
        {
            var timeline = session.ControlSession.GetTimelineProperties();
            if (timeline is null)
            {
                return (DateTimeOffset.MinValue, 0);
            }

            var duration = Math.Max(0, (timeline.EndTime - timeline.StartTime).TotalSeconds);
            return (timeline.LastUpdatedTime, duration);
        }
        catch
        {
            return (DateTimeOffset.MinValue, 0);
        }
    }

    // 浏览器识别与家族判定收敛在 MediaSourceKindPolicy（识别表含 Chromium 派生浏览器的自有 AUMId）。
    // Browser identification and family matching live in MediaSourceKindPolicy (its table covers the
    // Chromium-derived browsers' own AUMIds).
    private static bool IsExcludedFromAutomaticSelection(MediaSession session, string sourceId)
    {
        if (MediaSourceKindPolicy.IsBrowser(sourceId) ||
            MediaSourceKindPolicy.IsDedicatedMusicWebApp(sourceId) ||
            MediaSourceKindPolicy.TryResolveCanonicalFamily(sourceId) is not null)
        {
            return false;
        }

        if (MediaSourceKindPolicy.IsBlockedSource(sourceId))
        {
            return true;
        }

        Windows.Media.MediaPlaybackType? playbackType = null;
        try
        {
            playbackType = session.ControlSession.GetPlaybackInfo()?.PlaybackType;
        }
        catch
        {
            // The session can disappear mid-read; do not infer video from an unknown source.
        }

        return MediaSourceKindPolicy.IsExcludedFromAutomaticSelection(sourceId, playbackType);
    }

    private static bool IsBrowserSource(string sourceId) => MediaSourceKindPolicy.IsBrowser(sourceId);

    private static bool IsSameBrowserSource(string leftSourceId, string rightSourceId) =>
        MediaSourceKindPolicy.IsSameBrowserSource(leftSourceId, rightSourceId);

}
