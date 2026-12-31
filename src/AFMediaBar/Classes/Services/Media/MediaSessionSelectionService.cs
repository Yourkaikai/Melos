using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Services.Audio;
using AFMediaBar.Classes.Settings;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 维护当前媒体来源选择、自动跟随和浏览器会话重建缓冲。
/// Maintains the selected source, auto-follow behavior, and the browser session recreation grace period.
/// </summary>
public sealed class MediaSessionSelectionService : IDisposable, IMemoryPrunable
{
    internal static readonly TimeSpan AutoSwitchGracePeriod = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan BrowserHandover = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan ManualBrowserReconnect = TimeSpan.FromSeconds(15);
    private bool _selectedBrowserVideo;

    internal static bool MatchesBrowserMedia(bool video, Windows.Media.MediaPlaybackType? type) =>
        type != Windows.Media.MediaPlaybackType.Image && video == (type == Windows.Media.MediaPlaybackType.Video);

    private TimeSpan MissingSessionGracePeriod => IsManualSelection ? ManualBrowserReconnect : BrowserHandover;

    // The old key stays visible while waiting; it does not authorize commands until
    // the replacement is checked or the selection is cleared on the next refresh.
    internal bool IsBrowserReconnectPending => _missingSessionSinceUtc != default;

    // Retain the choice longer than the last song. A closed tab must not leave ghost playback.
    internal bool MissingBrowserDisplayExpired =>
        IsBrowserReconnectPending && ElapsedSince(_missingSessionSinceUtc) >= BrowserHandover;

    /// <summary>常规刷新周期。计时器只在自动切换或会话重建的宽限期内运行，因此这是"正在挣扎着切源"时的节奏。
    /// The ordinary refresh period. The timer only runs inside the auto-switch or session-recreation grace period, so this is the cadence while a
    /// switch is being resolved.</summary>
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromMilliseconds(200);

    /// <summary>剪枝后的刷新周期：宽限期是按时间戳判定的，放慢只是让恢复得晚一点，不会漏掉切换。
    /// The refresh period while pruned: the grace periods are decided from timestamps, so slowing down only delays the resolution instead of losing it.</summary>
    private static readonly TimeSpan PrunedRefreshInterval = TimeSpan.FromSeconds(1);
    private readonly MediaSessionCatalog _catalog;
    private readonly PlayerPresenceProbe<IReadOnlyCollection<string>>? _audioProbe;
    private readonly MediaSourceProcessResolver? _processResolver;
    private readonly DispatcherTimer _timer;
    private DispatcherTimer? _browserCheck;
    private static readonly TimeSpan BrowserCheckPeriod = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan BrowserSilenceRetry = TimeSpan.FromMilliseconds(350);
    private const int BrowserSilenceChecks = 2;
    private int _silenceChecksLeft;
    private string? _recheckBrowserSource;
    private long? _browserAudioUnavailableAt;
    internal TimeSpan BrowserRecheckDelay => _silenceChecksLeft > 0
        ? BrowserSilenceRetry * BrowserSilenceChecks + AutoSwitchGracePeriod + _timer.Interval
        : TimeSpan.Zero;
    private bool _displayOff;
    private string? _pendingAutoSwitchKey;
    private static TimeSpan ElapsedSince(DateTime start)
    {
        var elapsed = DateTime.UtcNow - start;
        // A backwards wall clock step must never pin a stale source until the clock catches up.
        return elapsed < TimeSpan.Zero ? TimeSpan.MaxValue : elapsed;
    }

    private DateTime _pendingAutoSwitchSinceUtc;
    private DateTime _missingSessionSinceUtc;
    private bool _browserRescanSent;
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
    internal event Action? AudioPresenceReady;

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
        if (diagnosticService is not null)
            _audioProbe = new(Application.Current.Dispatcher, diagnosticService.GetActiveAudioProcessNames);
        _processResolver = processResolver;
        _timer = new DispatcherTimer(DispatcherPriority.Background, Application.Current.Dispatcher)
        {
            Interval = RefreshInterval
        };
        _timer.Tick += OnTimerTick;
    }

    private void StartBrowserCheck(string? recheckSource = null)
    {
        if (_isDisposed || _displayOff || _audioProbe is null) return;
        if (_browserCheck is null)
        {
            _browserCheck = new DispatcherTimer(DispatcherPriority.Background, _timer.Dispatcher);
            _browserCheck.Tick += OnBrowserCheck;
        }
        _recheckBrowserSource = recheckSource;
        _silenceChecksLeft = recheckSource is null ? 0 : BrowserSilenceChecks;
        _browserCheck.Interval = recheckSource is null ? BrowserCheckPeriod : BrowserSilenceRetry;
        _browserCheck.Start();
    }

    private void StopBrowserCheck()
    {
        _silenceChecksLeft = 0;
        _recheckBrowserSource = null;
        _browserAudioUnavailableAt = null;
        _browserCheck?.Stop();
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
        _selectedBrowserVideo = false;
        if (IsBrowserSource(SelectedSourceId))
        {
            try { _selectedBrowserVideo = selected.ControlSession.GetPlaybackInfo()?.PlaybackType == Windows.Media.MediaPlaybackType.Video; }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException or UnauthorizedAccessException or NullReferenceException) { }
        }
        StopBrowserCheck();
        IsManualSelection = true;
        return true;
    }

    /// <summary>
    /// 按手动选择、宽限期和系统焦点优先级解析当前会话，并且只返回仍可读取的会话；全部会话已关闭或均不满足自动选择条件时返回空值。
    /// Resolves the current session using manual selection, grace-period, and system-focus precedence, returning only a
    /// still-readable session and null when every session is closed or excluded from automatic selection.
    /// </summary>
    public MediaSession? Resolve(IReadOnlyList<MediaSession> sessions, bool allowOtherMediaSources = false,
        bool followBrowserWhenIdle = false)
    {
        var selected = !IsBrowserReconnectPending
            ? sessions.FirstOrDefault(session => MediaSessionGuard.IsUsable(session) &&
                string.Equals(session.Id, SelectedKey, StringComparison.Ordinal))
            : FindRestoredSession(sessions);
        if (_recheckBrowserSource is { } pending && (!allowOtherMediaSources || !followBrowserWhenIdle ||
            !sessions.Any(s => MediaSessionGuard.IsUsable(s) &&
                string.Equals(MediaSessionGuard.GetSourceId(s), pending, StringComparison.OrdinalIgnoreCase) &&
                TryReadBrowser(s, DateTimeOffset.UtcNow, out _))))
            StopBrowserCheck();
        bool silent = false;
        if (!IsManualSelection && SelectedSourceId is { } autoId && IsBrowserSource(autoId) &&
            (!allowOtherMediaSources || !followBrowserWhenIdle || selected is null || !RetainBrowser(selected, out silent)))
        {
            // An automatic tab owns no reconnect grace. Immediately release a paused, removed or filtered tab.
            ClearSelection();
            if (silent) StartBrowserCheck(autoId);
            selected = null;
        }
        if (selected is not null)
        {
            SelectedKey = selected.Id;
            SelectedSourceId = MediaSessionGuard.GetSourceId(selected);
            if (IsManualSelection && IsBrowserSource(SelectedSourceId))
            {
                try
                {
                    var type = selected.ControlSession.GetPlaybackInfo()?.PlaybackType;
                    if (type is Windows.Media.MediaPlaybackType.Video or Windows.Media.MediaPlaybackType.Music)
                        _selectedBrowserVideo = type == Windows.Media.MediaPlaybackType.Video;
                }
                catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException
                    or UnauthorizedAccessException or NullReferenceException) { }
            }
            ClearMissingSession();
            return selected;
        }

        if (TryHoldMissingSession())
        {
            return null;
        }

        // A browser-only directory has no music selection while its handover timer runs.
        if (SelectedKey is not null || !allowOtherMediaSources || !followBrowserWhenIdle)
            ClearPendingAutoSwitch();
        ClearMissingSession();

        // Never include generic tabs in the music candidate pool.
        var now = DateTimeOffset.UtcNow;
        var focused = _catalog.GetFocusedSession();
        HashSet<string>? activeAudioProcesses = null;
        var candidates = sessions.Select(session =>
        {
            var usable = MediaSessionGuard.IsUsable(session);
            var sourceId = usable ? MediaSessionGuard.GetSourceId(session) : string.Empty;
            usable = usable && !IsExcludedFromAutomaticSelection(session, sourceId, allowOtherMediaSources);
            return new AutomaticSelectionCandidate(
                usable,
                usable && MediaSourceKindPolicy.IsBrowser(sourceId),
                usable && IsPlayingClaimTrusted(session, now, ref activeAudioProcesses),
                usable && IsPlayingClaimed(session),
                usable && focused is not null && string.Equals(session.Id, focused.Id, StringComparison.Ordinal));
        }).ToArray();

        var selectedIndex = ResolveAutomaticIndex(candidates);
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
    /// 1. 仅从允许自动选择的音乐来源（内置支持的桌面音乐播放器、专用音乐 PWA，以及用户在设置中放行且非视频类的音频播放器）中挑选：
    ///    时间轴新鲜且为系统焦点的播放中 → 其余时间轴新鲜的播放中 → 宣称播放中 → 系统焦点 → 首个可用；
    /// 2. 普通浏览器标签页永不参与自动选择（即使开启了其他来源放行，浏览器也仅支持用户手动切换），防止网页视频自动抢占音乐栏。
    /// Automatic selection order:
    /// 1. Selects only among auto-eligible music sources (integrated desktop players, dedicated music PWAs, and opted-in non-video audio players):
    ///    focused fresh playing → first fresh playing → claimed playing → focused → first usable;
    /// 2. Generic browser tabs are never auto-selected (manual selection only even when other media sources are opted in).
    /// </summary>
    internal static int ResolveAutomaticIndex(IReadOnlyList<AutomaticSelectionCandidate> candidates)
    {
        var firstFreshPlayingMusic = -1;
        var focusedMusic = -1;
        var firstClaimedPlayingMusic = -1;
        var firstUsableMusic = -1;

        for (var i = 0; i < candidates.Count; i++)
        {
            var candidate = candidates[i];
            if (!candidate.IsUsable || candidate.IsBrowser)
            {
                continue;
            }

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

        if (firstFreshPlayingMusic >= 0) return firstFreshPlayingMusic;
        if (firstClaimedPlayingMusic >= 0) return firstClaimedPlayingMusic;
        if (focusedMusic >= 0) return focusedMusic;
        return firstUsableMusic;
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
        bool allowOtherMediaSources = false,
        bool followBrowserWhenIdle = false)
    {
        var now = DateTimeOffset.UtcNow;
        var current = sessions.FirstOrDefault(session =>
            MediaSessionGuard.IsUsable(session) &&
            string.Equals(session.Id, SelectedKey, StringComparison.Ordinal));

        // 当前会话的"播放中"宣称要过时效核验：仍在播 = 时间轴佐证下宣称可信；
        // 宣称 Playing 但时间轴死了 = 停播谎报，当作"没在播"参与后续判定。
        // The current session's playing claim is verified for freshness: still playing = claim trusted behind a
        // fresh timeline; claiming Playing with a dead timeline = a stopped-source lie, treated as
        // "not playing" for everything below.
        HashSet<string>? activeAudioProcesses = null;
        var currentClaimed = observedCurrentPlaying ?? (current is not null && IsPlayingClaimed(current));
        var currentTrusted = observedCurrentPlaying ?? (current is not null && IsPlayingClaimTrusted(current, now, ref activeAudioProcesses));

        var follow = allowOtherMediaSources && followBrowserWhenIdle && !IsManualSelection;
        var currentIsBrowser = current is not null && IsBrowserSource(MediaSessionGuard.GetSourceId(current));
        MediaSession? replacement = null;
        var musicClaim = false;
        var newestMusicTimeline = DateTimeOffset.MinValue;
        foreach (var candidate in sessions)
        {
            var candidateSourceId = MediaSessionGuard.GetSourceId(candidate);
            if (!MediaSessionGuard.IsUsable(candidate) ||
                (current is not null && ReferenceEquals(candidate, current)) ||
                IsBrowserSource(candidateSourceId) ||
                IsExcludedFromAutomaticSelection(candidate, candidateSourceId, allowOtherMediaSources))
            {
                continue;
            }

            if (!IsPlayingClaimTrusted(candidate, now, ref activeAudioProcesses))
            {
                // A new player may be waiting on its first timeline. Never let
                // an unverified claim replace an already audible browser.
                if (follow && IsPlayingClaimed(candidate) &&
                    MediaPlaybackClaimPolicy.IsUnsetTimelineTimestamp(TryGetTimelineLastUpdated(candidate)))
                    musicClaim = true;
                continue;
            }
            var updated = TryGetTimelineLastUpdated(candidate);
            if (updated >= newestMusicTimeline)
            {
                newestMusicTimeline = updated;
                replacement = candidate;
            }
        }

        bool browserCandidate = false;
        if (follow && replacement is null && !musicClaim && !currentClaimed && !currentIsBrowser)
        {
            replacement = FindAudibleBrowser(sessions, ref activeAudioProcesses);
            if (replacement is null && _audioProbe?.IsPending == true)
            {
                // The shared asynchronous audio probe will request a refresh. Keep elapsed grace across a cache miss.
                _timer.Stop();
                return false;
            }
            browserCandidate = replacement is not null;
        }

        var signals = new MediaAutoSwitchSignals(
            CurrentExists: current is not null,
            CurrentIsPlaying: currentTrusted,
            CurrentPlayingClaimIsStale: currentClaimed && !currentTrusted,
            CurrentIsBrowserSource: currentIsBrowser,
            IsManualSelection: IsManualSelection,
            HasPlayingReplacement: replacement is not null,
            ReplacementMatchesPending: replacement is not null &&
                                       string.Equals(_pendingAutoSwitchKey, replacement.Id, StringComparison.Ordinal),
            SincePending: ElapsedSince(_pendingAutoSwitchSinceUtc),
            GracePeriod: AutoSwitchGracePeriod);
        var decision = follow ? MediaAutoSwitchPolicy.ResolveWithIdleBrowser(signals, browserCandidate)
            : MediaAutoSwitchPolicy.Resolve(signals);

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
                if (browserCandidate) StartBrowserCheck();
                else StopBrowserCheck();

                // 切换之后这一份是自动挑的：用户没有参与，自动跟随继续对它负责。
                // After a switch this selection is automatic: the user took no part in it, so auto-follow keeps managing it.
                IsManualSelection = false;
                return true;

            default:
                // 当前会话不存在时，仍要维持"会话临时缺失"的宽限：手动选中的浏览器会话重建期间媒体栏不该跳到别的来源。
                // While the current session is missing the missing-session grace still has to be maintained: the bar must not jump to another source while a
                // manually selected browser session is being recreated.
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
        IsBrowserReconnectPending &&
        ElapsedSince(_missingSessionSinceUtc) < MissingSessionGracePeriod &&
        IsBrowserSource(SelectedSourceId ?? string.Empty);

    /// <summary>
    /// 在手动选中的浏览器会话暂时消失时启动或维持恢复缓冲。
    /// Starts or maintains the recovery grace period while a manually selected browser session is temporarily missing.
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

        if (ElapsedSince(_missingSessionSinceUtc) >= MissingSessionGracePeriod)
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
        StopBrowserCheck();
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

        _displayOff = level >= MemoryPruneLevel.DisplayOff;
        if (_displayOff) StopBrowserCheck();
        else if (!IsManualSelection && SelectedSourceId is { } source && IsBrowserSource(source))
            StartBrowserCheck();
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
        _audioProbe?.Dispose();
        _timer.Stop();
        _timer.Tick -= OnTimerTick;
        StopBrowserCheck();
        if (_browserCheck is not null) _browserCheck.Tick -= OnBrowserCheck;
    }

    // After the initial handover only the exact identity selected by the user may return.
    internal bool MatchesMissingBrowserSource(string candidate) =>
        IsMissingSessionGraceActive && SelectedSourceId is { } source &&
        (string.Equals(candidate, source, StringComparison.OrdinalIgnoreCase) ||
         (!MissingBrowserDisplayExpired && IsSameBrowserSource(candidate, source)));

    // The catalog dictionary collapses multiple tabs with the same AUMID. Once
    // the selected tab disappears, a key alone is no longer a safe control target.
    internal bool IsBrowserReconnectPeer(string candidate, string? nativeId) =>
        string.Equals(candidate, SelectedSourceId, StringComparison.OrdinalIgnoreCase)
            ? string.Equals(candidate, nativeId, StringComparison.OrdinalIgnoreCase)
            : nativeId is not null && IsSameBrowserSource(candidate, nativeId);

    private MediaSession? FindRestoredSession(IReadOnlyList<MediaSession> sessions)
    {
        if (!IsMissingSessionGraceActive) return null;

        MediaSession? match = null;
        foreach (var session in sessions)
        {
            if (!MediaSessionGuard.IsUsable(session)) continue;
            var candidate = MediaSessionGuard.GetSourceId(session);
            if (!MatchesMissingBrowserSource(candidate)) continue;
            match = session;
            if (string.Equals(candidate, SelectedSourceId, StringComparison.OrdinalIgnoreCase)) break;
        }

        return match is not null && HasUniqueBrowserAudio(MediaSessionGuard.GetSourceId(match)) &&
            MediaSessionGuard.IsUsable(match) ? match : null;
    }

    private bool HasUniqueBrowserAudio(string id)
    {
        try
        {
            var unique = _catalog.GetUniqueNativeSession(nativeId => IsBrowserReconnectPeer(id, nativeId));
            if (unique is null || !string.Equals(unique.SourceAppUserModelId, id, StringComparison.OrdinalIgnoreCase))
                return false;

            // Check the live transport target, not a stale tab retained in the wrapper.
            var playback = unique.GetPlaybackInfo();
            return playback is not null && MatchesBrowserMedia(IsManualSelection && _selectedBrowserVideo, playback.PlaybackType);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            return false;
        }
    }

    // Closing one of two tabs with the same id can remove the only dictionary entry
    // even though Windows still lists the other tab. Refresh the existing manager
    // once per gap, and only after a unique original source has actually returned.
    internal bool TryReserveBrowserRescan(Func<string, bool> hasUnlistedAudio)
    {
        if (_browserRescanSent || !IsManualSelection || !IsMissingSessionGraceActive ||
            SelectedSourceId is not { } source || !hasUnlistedAudio(source)) return false;
        _browserRescanSent = true;
        return true;
    }

    private bool HasUnlistedAudio(string source) =>
        _catalog.TryGetSnapshot(out var sessions) &&
        !sessions.Any(s => string.Equals(MediaSessionGuard.GetSourceId(s), source, StringComparison.OrdinalIgnoreCase)) &&
        HasUniqueBrowserAudio(source);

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
        _browserRescanSent = false;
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

        if (TryReserveBrowserRescan(HasUnlistedAudio))
        {
            try { _catalog.ForceUpdate(); }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
            {
                Debug.WriteLine($"[MediaSessionSelection] Browser rescan interrupted: {ex.Message}");
            }
        }
        RefreshRequested?.Invoke();
    }

    private void OnBrowserCheck(object? sender, EventArgs args)
    {
        if (_isDisposed || _displayOff || IsManualSelection)
        {
            StopBrowserCheck();
            return;
        }
        if (_recheckBrowserSource is { } source)
        {
            // A clip handoff may briefly lose audio without a second SMTC event.
            // Stop as soon as admission has started. Never interrupt another
            // owner's debounce or keep polling an unselected browser.
            var filter = SettingsManager.Current.SmtcSourceFilter;
            if (!filter.CanAutoFollowBrowser || !MediaSourceFilterPolicy.IsAllowed(source, filter) ||
                _pendingAutoSwitchKey is not null || SelectedSourceId is not null)
            {
                StopBrowserCheck();
                return;
            }
            if (--_silenceChecksLeft == 0) StopBrowserCheck();
            _audioProbe?.Read(OnAudioPresenceReady, static _ => false);
            return;
        }
        if (SelectedSourceId is not { } id || !IsBrowserSource(id))
        {
            StopBrowserCheck();
            return;
        }
        RefreshRequested?.Invoke();
    }

    internal static bool CanFollowAudioTab(string source, Windows.Media.MediaPlaybackType? type,
        bool playing, DateTimeOffset updated, DateTimeOffset now) =>
        playing && MatchesBrowserMedia(false, type) &&
        // Browsers may publish just one timestamp at play or seek, and streams may have none.
        // Both admission and retention require a separate audio check. Normal takeover still needs freshness.
        updated <= now.AddSeconds(1) &&
        MediaSourceKindPolicy.CanFollowBrowser(source);

    private static bool TryReadBrowser(MediaSession session, DateTimeOffset now, out DateTimeOffset updated)
    {
        updated = default;
        try
        {
            var playback = session.ControlSession?.GetPlaybackInfo();
            if (playback is null) return false;
            updated = TryGetTimelineLastUpdated(session);
            return CanFollowAudioTab(MediaSessionGuard.GetSourceId(session), playback.PlaybackType,
                playback.PlaybackStatus == Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
                updated, now);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException
            or UnauthorizedAccessException or NullReferenceException) { return false; }
    }

    private bool RetainBrowser(MediaSession session, out bool silent)
    {
        silent = false;
        if (!TryReadBrowser(session, DateTimeOffset.UtcNow, out _)) return false;
        return RetainPlayingBrowserAudio(MediaSessionGuard.GetSourceId(session), Environment.TickCount64, out silent);
    }

    internal bool RetainPlayingBrowserAudio(string sourceId, long now, out bool silent)
    {
        silent = false;
        if (_audioProbe is null || _isDisposed || _displayOff || IsManualSelection ||
            !string.Equals(SelectedSourceId, sourceId, StringComparison.OrdinalIgnoreCase))
            return false;
        HashSet<string>? active = null;
        bool audible = HasActiveAudioSessionForSource(sourceId, ref active);
        if (active is ApplicationVolumeService.ProcessActivity { AccessDenied: true }) return false;
        if (audible || active is not null and not ApplicationVolumeService.ProcessActivity { Complete: false })
        {
            _browserAudioUnavailableAt = null;
            silent = !audible;
            return audible;
        }

        // A busy/failed scan cannot admit any tab. A previously verified tab
        // still reporting Playing may wait through one normal rescan, not forever.
        _browserAudioUnavailableAt ??= now;
        return now - _browserAudioUnavailableAt.Value < 2 * BrowserCheckPeriod.TotalMilliseconds;
    }

    private MediaSession? FindAudibleBrowser(IReadOnlyList<MediaSession> sessions, ref HashSet<string>? active)
    {
        MediaSession? best = null;
        var newest = DateTimeOffset.MinValue;
        var now = DateTimeOffset.UtcNow;
        foreach (var session in sessions)
        {
            if (!MediaSessionGuard.IsUsable(session) || !TryReadBrowser(session, now, out var updated) ||
                !HasActiveAudioSessionForSource(MediaSessionGuard.GetSourceId(session), ref active)) continue;
            if (best is null || updated > newest)
            {
                newest = updated;
                best = session;
            }
        }
        return best;
    }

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
            return MediaSessionGuard.ReportsPlaying(session);
        }
        catch
        {
            return false;
        }
    }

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
        return !string.IsNullOrWhiteSpace(sourceId) &&
               MediaPlaybackClaimPolicy.CanVerifyByAudio(lastUpdated, durationSeconds, IsBrowserSource(sourceId), sourceId) &&
               HasActiveAudioSessionForSource(sourceId, ref activeAudioProcesses);
    }

    internal bool HasRecentSpotifyAudio() =>
        _audioProbe?.Read(null)?.Contains("Spotify", StringComparer.OrdinalIgnoreCase) == true;

    internal Task<bool> AwaitSpotifyAudioAsync() =>
        _audioProbe is null ? Task.FromResult(false) : AwaitSpotifyAudioAsync(_audioProbe, TimeSpan.FromMilliseconds(600));

    // A Loaded-priority command can overtake the Background-priority audio publication.
    // Join that scan instead of sampling twice or spinning on the dispatcher.
    internal static async Task<bool> AwaitSpotifyAudioAsync(
        PlayerPresenceProbe<IReadOnlyCollection<string>> probe, TimeSpan budget)
    {
        static bool Audible(IReadOnlyCollection<string>? active) =>
            active?.Contains("Spotify", StringComparer.OrdinalIgnoreCase) == true;
        var completed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Ready()
        {
            if (!completed.Task.IsCompleted) completed.TrySetResult(Audible(probe.Read(null)));
        }
        if (probe.Read(Ready) is { } active) return Audible(active);
        if (!probe.IsPending) return false;
        try { return await completed.Task.WaitAsync(budget).ConfigureAwait(false); }
        catch (TimeoutException)
        {
            completed.TrySetResult(false);
            return false;
        }
    }

    private bool HasActiveAudioSessionForSource(string sourceId, ref HashSet<string>? activeAudioProcesses)
    {
        if (_audioProbe is null)
        {
            return false;
        }

        if (activeAudioProcesses is null)
        {
            if (_audioProbe.Read(OnAudioPresenceReady) is not { } observed) return false;
            activeAudioProcesses = observed as ApplicationVolumeService.ProcessActivity ??
                new HashSet<string>(observed, StringComparer.OrdinalIgnoreCase);
        }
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

    private void OnAudioPresenceReady()
    {
        // Re-run selection against the current sessions. Never transfer a
        // playing claim from the session that triggered the background read.
        if (!_isDisposed) AudioPresenceReady?.Invoke();
    }

    /// <summary>读取时间轴最后更新时间；会话读取失败时返回默认零值（= 从未佐证）。
    /// Reads the timeline's last update; a failed read returns the default zero value (= never backed).</summary>
    internal static DateTimeOffset TryGetTimelineLastUpdated(MediaSession session) =>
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

    // 浏览器识别与自动选择拦截收敛在 MediaSourceKindPolicy。
    // Browser identification and automatic-selection exclusions live in MediaSourceKindPolicy.
    private static bool IsExcludedFromAutomaticSelection(
        MediaSession session,
        string sourceId,
        bool allowOtherMediaSources)
    {
        if (MediaSourceKindPolicy.IsSupportedMusicSource(sourceId))
        {
            return false;
        }

        if (MediaSourceKindPolicy.IsBlockedSource(sourceId, allowOtherMediaSources) ||
            MediaSourceKindPolicy.IsBrowser(sourceId))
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

        return MediaSourceKindPolicy.IsExcludedFromAutomaticSelection(sourceId, playbackType, allowOtherMediaSources);
    }

    private static bool IsBrowserSource(string sourceId) => MediaSourceKindPolicy.IsBrowser(sourceId);

    private static bool IsSameBrowserSource(string leftSourceId, string rightSourceId) =>
        MediaSourceKindPolicy.IsSameBrowserSource(leftSourceId, rightSourceId);
}
